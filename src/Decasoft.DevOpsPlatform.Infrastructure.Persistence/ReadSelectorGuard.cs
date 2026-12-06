using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

// Reads run with NoTracking, so a returned entity would silently lose every later change. Navigations read
// inside the selector are fine; only what the selector can put into its result is checked.
// Not covered: an entity read back through a member of a values-only type (a GCHandle encoded in a long field, say), and anything
// read from static state, a captured variable or a constant whose own declared type does not show the entity (object, List<object>,
// an unrelated interface, an unsealed holder, a native-integer handle).
internal static class ReadSelectorGuard
{
    private static readonly ConditionalWeakTable<IModel, ModelEntities> Models = new();

    private static readonly HashSet<string> ScalarAggregates =
    [
        nameof(Enumerable.Count), nameof(Enumerable.LongCount), nameof(Enumerable.Any), nameof(Enumerable.All),
        nameof(Enumerable.Contains), nameof(Enumerable.Sum), nameof(Enumerable.Average), nameof(Enumerable.Min), nameof(Enumerable.Max),
    ];

    public static void EnsureNoEntity(IModel model, LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(selector);

        var entities = Models.GetValue(model, static m => new ModelEntities(m));
        if (Carries(selector.Body, entities))
        {
            throw new InvalidOperationException(
                $"A read selector returns '{selector.ReturnType.Name}', which is or contains an entity. Project to a DTO, or use a GetForUpdate method.");
        }
    }

    // The static type misses an entity behind a wider type, so every expression that can reach the result is walked. Fail closed:
    // a method call carries what it is given, except a LINQ projection (its lambdas are walked) or a scalar aggregate that can't hide one.
    private static bool Carries(Expression? expression, ModelEntities entities)
    {
        switch (expression)
        {
            case null:
                return false;
            case LambdaExpression lambda:
                return Carries(lambda.Body, entities);
            case UnaryExpression { NodeType: ExpressionType.Quote } quote:
                return Carries(quote.Operand, entities);
        }

        if (entities.ContainsEntity(expression.Type))
        {
            return true;
        }

        return expression switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } unary =>
                Carries(unary.Operand, entities),
            NewExpression created => created.Arguments.Any(argument => Carries(argument, entities)),
            MemberInitExpression init => Carries(init.NewExpression, entities) || init.Bindings.Any(binding => BindsEntity(binding, entities)),
            ListInitExpression list => Carries(list.NewExpression, entities) || InitializersCarry(list.Initializers, entities),
            NewArrayExpression array => array.Expressions.Any(item => Carries(item, entities)),
            ConditionalExpression conditional => Carries(conditional.IfTrue, entities) || Carries(conditional.IfFalse, entities),
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce => Carries(coalesce.Left, entities) || Carries(coalesce.Right, entities),
            BinaryExpression { NodeType: ExpressionType.ArrayIndex } index => Carries(index.Left, entities),
            InvocationExpression invocation => Carries(invocation.Expression, entities) || invocation.Arguments.Any(argument => Carries(argument, entities)),
            MemberExpression member => entities.CanHide(member.Type) && Carries(member.Expression, entities),
            MethodCallExpression call => CallCarries(call, entities),
            ParameterExpression or ConstantExpression => false,
            _ => entities.CanHide(expression.Type),
        };
    }

    private static bool CallCarries(MethodCallExpression call, ModelEntities entities)
    {
        var linq = call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(Queryable);
        if (linq && ScalarAggregates.Contains(call.Method.Name) && !entities.CanHide(call.Type))
        {
            return false;
        }

        if (linq && call.Method.Name is nameof(Enumerable.Select) or nameof(Enumerable.SelectMany)
            && call.Arguments.Skip(1).Select(StripQuote).OfType<LambdaExpression>().ToList() is [.., var result] lambdas)
        {
            return ProjectionCarries(call.Arguments[0], lambdas, result, entities);
        }

        return Carries(call.Object, entities) || call.Arguments.Any(argument => Carries(argument, entities));
    }

    // An entity-typed lambda parameter shows in the body's types; any other parameter can stand for what its source holds.
    private static bool ProjectionCarries(Expression source, List<LambdaExpression> lambdas, LambdaExpression result, ModelEntities entities) =>
        Carries(result.Body, entities)
        || (!entities.ContainsEntity(result.Parameters[0].Type) && Carries(source, entities))
        || (lambdas.Count == 2 && !entities.ContainsEntity(result.Parameters[1].Type) && Carries(lambdas[0].Body, entities));

    private static Expression StripQuote(Expression expression) =>
        expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression;

    private static bool InitializersCarry(IEnumerable<ElementInit> initializers, ModelEntities entities) =>
        initializers.Any(item => item.Arguments.Any(argument => Carries(argument, entities)));

    private static bool BindsEntity(MemberBinding binding, ModelEntities entities) => binding switch
    {
        MemberAssignment assignment => Carries(assignment.Expression, entities),
        MemberMemberBinding nested => nested.Bindings.Any(inner => BindsEntity(inner, entities)),
        MemberListBinding list => InitializersCarry(list.Initializers, entities),
        _ => true,
    };

    private sealed class ModelEntities(IModel model)
    {
        private const string AppAssemblyPrefix = "Decasoft.DevOpsPlatform.";

        private static readonly HashSet<Type> PlainValues =
        [
            typeof(string), typeof(decimal), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan), typeof(Guid),
        ];

        private readonly Type[] _entityTypes = [.. model.GetEntityTypes().Where(e => !e.HasSharedClrType).Select(e => e.ClrType).Distinct()];
        private readonly ConcurrentDictionary<Type, bool> _containsEntity = new();
        private readonly ConcurrentDictionary<Type, bool> _canHide = new();

        public bool ContainsEntity(Type type) => _containsEntity.GetOrAdd(type, t => Search(t, IsEntityOrEntityBase, []));

        // Fail closed: only plain values, and the app's own sealed non-entity types made of them, are trusted by type not to hold a
        // reference (limits in the class comment). Object, interfaces, unsealed classes, delegates, and framework or third-party types can.
        public bool CanHide(Type type) => _canHide.GetOrAdd(type, t => !HoldsOnlyValues(t, []));

        private bool HoldsOnlyValues(Type type, HashSet<Type> visited)
        {
            // nint and nuint are pointer-sized handles by type, and a pointer can address anything; a handle read from static
            // or captured state is not covered (class comment).
            if (type == typeof(nint) || type == typeof(nuint) || type.IsPointer || type.IsFunctionPointer)
            {
                return false;
            }

            if (type.IsPrimitive || type.IsEnum || PlainValues.Contains(type))
            {
                return true;
            }

            if (Nullable.GetUnderlyingType(type) is { } underlying)
            {
                return HoldsOnlyValues(underlying, visited);
            }

            if (type.IsArray)
            {
                return HoldsOnlyValues(type.GetElementType()!, visited);
            }

            if (!visited.Add(type))
            {
                return true;
            }

            if (IsEntityOrEntityBase(type)
                || !(type.IsValueType || type.IsSealed)
                || type.Assembly.GetName().Name?.StartsWith(AppAssemblyPrefix, StringComparison.Ordinal) != true)
            {
                return false;
            }

            return InstanceFields(type).All(field => HoldsOnlyValues(field.FieldType, visited));
        }

        private static IEnumerable<FieldInfo> InstanceFields(Type type)
        {
            for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
            {
                foreach (var field in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    yield return field;
                }
            }
        }

        private static bool Search(Type type, Func<Type, bool> isTarget, HashSet<Type> visited)
        {
            if (type.IsPrimitive || type.IsEnum || type == typeof(string) || !visited.Add(type))
            {
                return false;
            }

            if (isTarget(type))
            {
                return true;
            }

            if (type.IsArray)
            {
                return Search(type.GetElementType()!, isTarget, visited);
            }

            if (type.IsGenericType && type.GetGenericArguments().Any(argument => Search(argument, isTarget, visited)))
            {
                return true;
            }

            // A framework type's own members are not searched: List<T> shows its entity in T, and one hidden behind
            // object or an interface is CanHide's question.
            if (type.Namespace is "System" || type.Namespace?.StartsWith("System.", StringComparison.Ordinal) == true)
            {
                return false;
            }

            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(property => Search(property.PropertyType, isTarget, visited))
                || type.GetFields(BindingFlags.Public | BindingFlags.Instance).Any(field => Search(field.FieldType, isTarget, visited));
        }

        // A base class or interface of an entity can hold one too; object is left to the expression walk.
        private bool IsEntityOrEntityBase(Type type) =>
            type != typeof(object)
            && _entityTypes.Any(entity => entity.IsAssignableFrom(type) || type.IsAssignableFrom(entity));
    }
}
