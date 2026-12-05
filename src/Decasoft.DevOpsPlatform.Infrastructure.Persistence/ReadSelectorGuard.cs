using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

/// <summary>
/// Read methods run with NoTracking, so an entity returned from one loses every later change silently.
/// They therefore reject a selector whose result type is, or contains, an entity type (docs/17, "Repositories
/// and services"). Touching navigations inside the expression is fine; only the result type is checked.
/// </summary>
internal static class ReadSelectorGuard
{
    private static readonly Type[] EntityTypes =
    [
        typeof(AuditableEntity),
        typeof(ResourceChangeRecord),
        typeof(InventoryItem),
        typeof(InventoryScan),
    ];

    public static void EnsureNoEntity<TResult>()
    {
        if (ContainsEntity(typeof(TResult), depth: 0))
        {
            throw new InvalidOperationException(
                $"A read selector returns '{typeof(TResult).Name}', which is or contains an entity. Project to a DTO, or use a GetForUpdate method.");
        }
    }

    internal static bool ContainsEntity(Type type, int depth)
    {
        // Anonymous wrappers, tuples, collections and their element types; a short depth is enough for projections.
        if (depth > 3 || type.IsPrimitive || type == typeof(string))
        {
            return false;
        }

        if (EntityTypes.Any(entity => entity.IsAssignableFrom(type)))
        {
            return true;
        }

        if (type.IsArray)
        {
            return ContainsEntity(type.GetElementType()!, depth + 1);
        }

        if (type.IsGenericType && type.GetGenericArguments().Any(argument => ContainsEntity(argument, depth + 1)))
        {
            return true;
        }

        // Anonymous types and other compiler-made wrappers: look at their properties.
        return type.Namespace is null
            && type.GetProperties().Any(property => ContainsEntity(property.PropertyType, depth + 1));
    }
}
