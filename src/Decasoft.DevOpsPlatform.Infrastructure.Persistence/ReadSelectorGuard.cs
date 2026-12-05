using Decasoft.DevOpsPlatform.Domain.Changes;
using Decasoft.DevOpsPlatform.Domain.Common;
using Decasoft.DevOpsPlatform.Domain.Inventory;
using Decasoft.DevOpsPlatform.Domain.Users;

namespace Decasoft.DevOpsPlatform.Infrastructure.Persistence;

// Reads run with NoTracking, so a returned entity would silently lose every later change. Only the result
// type is checked: navigations inside the expression are fine.
internal static class ReadSelectorGuard
{
    private static readonly Type[] EntityTypes =
    [
        typeof(AuditableEntity),
        typeof(ResourceChangeRecord),
        typeof(InventoryItem),
        typeof(InventoryScan),
        typeof(User),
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
        // Projections nest shallowly (wrappers, tuples, collections), so a short depth is enough.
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

        // Anonymous types have no namespace: look at their properties.
        return type.Namespace is null
            && type.GetProperties().Any(property => ContainsEntity(property.PropertyType, depth + 1));
    }
}
