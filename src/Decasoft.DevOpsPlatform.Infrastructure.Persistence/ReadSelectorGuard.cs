using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

// Reads run with NoTracking, so a returned entity would silently lose every later change. Navigations read
// inside the selector are fine; only what the selector puts into its result is checked.
internal static class ReadSelectorGuard
{
    private const int MaxDepth = 3;

    private static readonly ConditionalWeakTable<IModel, ModelEntities> Models = new();

    private static readonly HashSet<string> SequencePassThrough =
    [
        nameof(Enumerable.AsEnumerable), nameof(Queryable.AsQueryable), nameof(Enumerable.Cast), nameof(Enumerable.OfType),
        nameof(Enumerable.ToList), nameof(Enumerable.ToArray), nameof(Enumerable.ToHashSet),
        nameof(Enumerable.Where), nameof(Enumerable.OrderBy), nameof(Enumerable.OrderByDescending),
        nameof(Enumerable.ThenBy), nameof(Enumerable.ThenByDescending), nameof(Enumerable.Take), nameof(Enumerable.Skip),
        nameof(Enumerable.Distinct), nameof(Enumerable.DefaultIfEmpty), nameof(Enumerable.Concat), nameof(Enumerable.Union),
        nameof(Enumerable.First), nameof(Enumerable.FirstOrDefault), nameof(Enumerable.Single), nameof(Enumerable.SingleOrDefault),
        nameof(Enumerable.Last), nameof(Enumerable.LastOrDefault), nameof(Enumerable.ElementAt), nameof(Enumerable.ElementAtOrDefault),
    ];

    public static void EnsureNoEntity<TSource, TResult>(IModel model, Expression<Func<TSource, TResult>> selector)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(selector);

        var entities = Models.GetValue(model, static m => new ModelEntities(m));
        if (entities.ContainsEntity(typeof(TResult)) || PutsEntityInResult(selector.Body, entities))
        {
            throw new InvalidOperationException(
                $"A read selector returns '{typeof(TResult).Name}', which is or contains an entity. Project to a DTO, or use a GetForUpdate method.");
        }
    }

    // The static type misses an entity stored as object or an interface, so the expressions that become the
    // result (constructor arguments, member bindings, array items, branches, projected sequences) are walked too.
    private static bool PutsEntityInResult(Expression? expression, ModelEntities entities)
    {
        if (expression is null)
        {
            return false;
        }

        if (entities.ContainsEntity(expression.Type))
        {
            return true;
        }

        return expression switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } unary =>
                PutsEntityInResult(unary.Operand, entities),
            NewExpression created => created.Arguments.Any(argument => PutsEntityInResult(argument, entities)),
            MemberInitExpression init => PutsEntityInResult(init.NewExpression, entities) || init.Bindings.Any(binding => BindsEntity(binding, entities)),
            ListInitExpression list => PutsEntityInResult(list.NewExpression, entities)
                || list.Initializers.Any(item => item.Arguments.Any(argument => PutsEntityInResult(argument, entities))),
            NewArrayExpression array => array.Expressions.Any(item => PutsEntityInResult(item, entities)),
            ConditionalExpression conditional => PutsEntityInResult(conditional.IfTrue, entities) || PutsEntityInResult(conditional.IfFalse, entities),
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce => PutsEntityInResult(coalesce.Left, entities) || PutsEntityInResult(coalesce.Right, entities),
            MethodCallExpression call => CallPutsEntityInResult(call, entities),
            _ => false,
        };
    }

    private static bool CallPutsEntityInResult(MethodCallExpression call, ModelEntities entities)
    {
        if (call.Method.DeclaringType != typeof(Enumerable) && call.Method.DeclaringType != typeof(Queryable))
        {
            return false;
        }

        if (call.Method.Name is nameof(Enumerable.Select) or nameof(Enumerable.SelectMany))
        {
            return call.Arguments.Skip(1).Any(argument => StripQuote(argument) is LambdaExpression lambda && PutsEntityInResult(lambda.Body, entities));
        }

        return SequencePassThrough.Contains(call.Method.Name)
            && call.Arguments.Any(argument => StripQuote(argument) is not LambdaExpression && PutsEntityInResult(argument, entities));
    }

    private static Expression StripQuote(Expression expression) =>
        expression is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : expression;

    private static bool BindsEntity(MemberBinding binding, ModelEntities entities) => binding switch
    {
        MemberAssignment assignment => PutsEntityInResult(assignment.Expression, entities),
        MemberMemberBinding nested => nested.Bindings.Any(inner => BindsEntity(inner, entities)),
        MemberListBinding list => list.Initializers.Any(item => item.Arguments.Any(argument => PutsEntityInResult(argument, entities))),
        _ => false,
    };

    private sealed class ModelEntities(IModel model)
    {
        private readonly Type[] _entityTypes = [.. model.GetEntityTypes().Where(e => !e.HasSharedClrType).Select(e => e.ClrType).Distinct()];
        private readonly ConcurrentDictionary<Type, bool> _verdicts = new();

        public bool ContainsEntity(Type type) => _verdicts.GetOrAdd(type, t => Inspect(t, depth: 0));

        private bool Inspect(Type type, int depth)
        {
            if (depth > MaxDepth || type.IsPrimitive || type.IsEnum || type == typeof(string))
            {
                return false;
            }

            if (IsEntityOrEntityBase(type))
            {
                return true;
            }

            if (type.IsArray)
            {
                return Inspect(type.GetElementType()!, depth + 1);
            }

            if (type.IsGenericType && type.GetGenericArguments().Any(argument => Inspect(argument, depth + 1)))
            {
                return true;
            }

            // Framework types (DateTimeOffset, Guid, List<T>) hold no entity beyond their type arguments.
            if (type.Namespace is "System" || type.Namespace?.StartsWith("System.", StringComparison.Ordinal) == true)
            {
                return false;
            }

            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(property => Inspect(property.PropertyType, depth + 1))
                || type.GetFields(BindingFlags.Public | BindingFlags.Instance).Any(field => Inspect(field.FieldType, depth + 1));
        }

        // A base class or interface of an entity can hold one too; object is left to the expression walk.
        private bool IsEntityOrEntityBase(Type type) =>
            type != typeof(object)
            && _entityTypes.Any(entity => entity.IsAssignableFrom(type) || type.IsAssignableFrom(entity));
    }
}
