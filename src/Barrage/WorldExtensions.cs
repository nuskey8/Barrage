using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Barrage
{
    public static class WorldExtensions
    {
        public static void ForEach(this World world, EntityQuery query)
        {
            throw new NotImplementedException("The code is not generated correctly.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T GetComponent<T>(this World world, Entity entity)
            where T : unmanaged
        {
            if (!world.TryGetComponent<T>(entity, out var component)) ThrowHelper.ThrowComponentHasNotBeenAddedToEntity(typeof(T));
            return component;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetComponent(this World world, Entity entity, Type type, [NotNullWhen(true)] out object? component)
        {
            return ComponentRegistry.GetNonGenericDelegates(type)
                .TryGetComponent(world, entity, out component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetComponent(this World world, Entity entity, object value)
        {
            ComponentRegistry.GetNonGenericDelegates(value.GetType())
                .SetComponent(world, entity, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool AddComponent(this World world, Entity entity, object value)
        {
            return ComponentRegistry.GetNonGenericDelegates(value.GetType())
                .AddComponent(world, entity, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool RemoveComponent(this World world, Entity entity, Type type)
        {
            return ComponentRegistry.GetNonGenericDelegates(type)
                .RemoveComponent(world, entity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static object GetComponent(this World world, Entity entity, Type type)
        {
            if (!world.TryGetComponent(entity, type, out var component)) ThrowHelper.ThrowComponentHasNotBeenAddedToEntity(type);
            return component!;
        }
    }
}