using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Barrage;

public partial class World : IDisposable
{
    public static World Create()
    {
        var world = new World();
        worlds.Add(world);
        return world;
    }

    static FastListCore<World> worlds;
    public static ReadOnlySpan<World> Worlds => worlds.AsSpan();

    readonly EntityStorage entityStorage = new();
    readonly ManagedComponentStorage managedComponentStorage = new();
    readonly WorldEvents events = new();
    FastListCore<Archetype> archetypes;
    bool isDisposed;

    public bool IsDisposed => isDisposed;

    World()
    {
    }

    public Entity CreateEntity()
    {
        return CreateEntity([]);
    }

    public Entity CreateEntity(ReadOnlySpan<ComponentType> componentTypes)
    {
        var archetype = CreateArchetype(componentTypes);
        return CreateEntity(archetype);
    }

    public Entity CreateEntity(Archetype archetype)
    {
        ThrowIfDisposed();

        var lastChunk = archetype.GetOrCreateLastChunk();

        var slot = new EntitySlot
        {
            Archetype = archetype,
            ChunkIndex = archetype.ChunkCount - 1,
            EntityIndex = lastChunk.Count,
        };

        var entity = entityStorage.Create(slot);
        lastChunk.Add(entity);

        events.OnEntityCreated?.Invoke(entity);

        foreach (var componentType in archetype.GetComponentTypes())
        {
            events.GetCallComponentAddedHandler(componentType)?.Invoke(this, entity);
        }

        return entity;
    }

    public bool Exists(Entity entity)
    {
        ThrowIfDisposed();

        return entityStorage.Exists(entity);
    }

    public void DestroyEntity(Entity entity)
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        var chunk = slot.GetChunk();

        // Release ManagedComponent<T>
        foreach (var type in chunk.Archetype.GetComponentTypes())
        {
            if (type.IsManagedComponent)
            {
                // This is safe because ManagedComponent<T> has a constant size.
                var managedComponent = Unsafe.Add(ref Unsafe.As<byte, ManagedComponent<object>>(ref chunk.GetComponentReference(type)), slot.EntityIndex);
                if (managedComponent.HasValue)
                {
                    managedComponentStorage.RemoveAt(managedComponent.Index);
                }
            }
        }

        if (chunk.Count == 1)
        {
            chunk.Clear();
        }
        else
        {
            chunk.RemoveAtSwapback(slot.EntityIndex, out var swappedEntity);

            // update slot
            ref var swappedEntitySlot = ref entityStorage.GetSlot(swappedEntity);
            swappedEntitySlot.EntityIndex = slot.EntityIndex;
        }

        // clear storage
        entityStorage.Destroy(entity);

        events.OnEntityDestroyed?.Invoke(entity);
    }

    public void DestroyEntity(EntityQuery query)
    {
        ThrowIfDisposed();

        using var entitiesToDestroy = new PooledList<Entity>();
        using var managedComponentsToRemove = new PooledList<(ComponentType Type, ManagedComponent<object> Component)>();

        // Collect all entities that match the query
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;

            foreach (var chunk in archetype.Chunks)
            {
                var entities = chunk.GetEntities();
                for (int i = 0; i < entities.Length; i++)
                {
                    entitiesToDestroy.Add(entities[i]);

                    // Collect managed components for cleanup
                    foreach (var type in archetype.GetComponentTypes())
                    {
                        if (type.IsManagedComponent)
                        {
                            var managedComponent = Unsafe.Add(ref Unsafe.As<byte, ManagedComponent<object>>(ref chunk.GetComponentReference(type)), i);
                            if (managedComponent.HasValue)
                            {
                                managedComponentsToRemove.Add((type, managedComponent));
                            }
                        }
                    }
                }
            }
        }

        // Destroy entities in bulk
        foreach (var entity in entitiesToDestroy.AsSpan())
        {
            ref var slot = ref entityStorage.GetSlot(entity);
            var chunk = slot.GetChunk();

            if (chunk.Count == 1)
            {
                chunk.Clear();
            }
            else
            {
                chunk.RemoveAtSwapback(slot.EntityIndex, out var swappedEntity);
                if (entityStorage.Exists(swappedEntity))
                {
                    ref var swappedEntitySlot = ref entityStorage.GetSlot(swappedEntity);
                    swappedEntitySlot.EntityIndex = slot.EntityIndex;
                }
            }

            entityStorage.Destroy(entity);
            events.OnEntityDestroyed?.Invoke(entity);
        }

        // Clean up managed components
        foreach (var (type, component) in managedComponentsToRemove.AsSpan())
        {
            managedComponentStorage.RemoveAt(component.Index);
        }

        query.DisposeIfNotPreserved();
    }

    public Archetype GetEntityArchetype(Entity entity)
    {
        ThrowIfDisposed();
        ref var slot = ref entityStorage.GetSlot(entity);
        return slot.Archetype;
    }

    public bool AddComponent<T>(Entity entity, in T component = default)
        where T : unmanaged
    {
        ThrowIfDisposed();

        if (typeof(T) == typeof(Entity)) ThrowHelper.ThrowCannotAddEntityAsComponent();

        ref var slot = ref entityStorage.GetSlot(entity);
        if (slot.Archetype.HasComponent<T>())
        {
            slot.Archetype.UnsafeSetComponent(ref slot, component);
            return false;
        }

        // Create new archtype
        ReadOnlySpan<ComponentType> newComponents = [.. slot.Archetype.GetComponentTypes(), ComponentRegistry.GetComponentTypeUnmanaged<T>()];
        var newArchetype = CreateArchetype(newComponents);

        // Move Entity
        var srcChunk = slot.GetChunk();
        var dstChunk = newArchetype.GetOrCreateLastChunk();

        dstChunk.Add(entity);
        ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);
        ref var dstReference = ref dstChunk.GetComponentArray<T>()[dstChunk.Count - 1];
        dstReference = component;

        MoveEntitySlot(ref slot, srcChunk, dstChunk);

        events.GetOnComponentAdded<T>()?.Invoke(entity, ref dstReference);

        return true;
    }

    public void AddComponent(Entity entity, ReadOnlySpan<ComponentType> componentTypes)
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);

        // Create new archtype
        ReadOnlySpan<ComponentType> newComponents = [.. slot.Archetype.GetComponentTypes(), .. componentTypes];
        var newArchetype = CreateArchetype(newComponents);

        // Move Entity
        var srcChunk = slot.GetChunk();
        var dstChunk = newArchetype.GetOrCreateLastChunk();

        dstChunk.Add(entity);
        ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

        MoveEntitySlot(ref slot, srcChunk, dstChunk);

        foreach (var componentType in newComponents)
        {
            events.GetCallComponentAddedHandler(componentType)?.Invoke(this, entity);
        }
    }

    public void RemoveComponent(Entity entity, ReadOnlySpan<ComponentType> componentTypes)
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        foreach (var type in componentTypes)
        {
            if (!slot.Archetype.HasComponent(type))
            {
                ThrowHelper.ThrowComponentHasNotBeenAddedToEntity(type.Type);
            }
        }

        // Create new archetype
        using var newComponents = new PooledList<ComponentType>();
        using var managedComponentsRemoved = new PooledList<ManagedComponent<object>>();

        // 1. Create bitset
        Span<byte> bitSet = stackalloc byte[ComponentRegistry.Count / 8 + 1];
        foreach (var type in componentTypes)
        {
            var byteIndex = type.Id / 8;
            var bitOffset = type.Id % 8;
            bitSet[byteIndex] |= (byte)(1 << bitOffset);
        }

        // 2. check bitset
        foreach (var type in slot.Archetype.GetComponentTypes())
        {
            var byteIndex = type.Id / 8;
            var bitOffset = type.Id % 8;
            if ((bitSet[byteIndex] & (1 << bitOffset)) == 0)
            {
                newComponents.Add(type);
            }
            else
            {
                if (type.IsManagedComponent)
                {
                    var managedComponent = Unsafe.Add(ref Unsafe.As<byte, ManagedComponent<object>>(ref slot.GetChunk().GetComponentReference(type)), slot.EntityIndex);
                    managedComponentsRemoved.Add(managedComponent);
                }
            }
        }

        var newArchetype = CreateArchetype(newComponents.AsSpan());

        // Move entity
        var srcChunk = slot.GetChunk();
        var dstChunk = newArchetype.GetOrCreateLastChunk();

        dstChunk.Add(entity);
        ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

        // Invoke events
        foreach (var type in componentTypes)
        {
            events.GetCallComponentRemovedHandler(type)?.Invoke(this, entity);
        }

        MoveEntitySlot(ref slot, srcChunk, dstChunk);

        // Remove managed components
        foreach (var managedComponent in managedComponentsRemoved.AsSpan())
        {
            if (managedComponent.HasValue)
            {
                managedComponentStorage.RemoveAt(managedComponent.Index);
            }
        }
    }

    public bool RemoveComponent<T>(Entity entity)
        where T : unmanaged
    {
        return RemoveComponent<T>(entity, out _);
    }

    public bool RemoveComponent<T>(Entity entity, out T component)
        where T : unmanaged
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        if (!slot.Archetype.HasComponent<T>())
        {
            component = default;
            return false;
        }

        // get component for event call
        component = slot.Archetype.GetComponent<T>(ref slot);

        // Create new archetype
        using var newComponents = new PooledList<ComponentType>();
        var componentType = ComponentRegistry.GetComponentTypeUnmanaged<T>();
        foreach (var type in slot.Archetype.GetComponentTypes())
        {
            if (type != componentType) newComponents.Add(type);
        }

        var newArchetype = CreateArchetype(newComponents.AsSpan());

        // Move entity
        var srcChunk = slot.GetChunk();
        var dstChunk = newArchetype.GetOrCreateLastChunk();

        dstChunk.Add(entity);
        ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

        // Invoke events
        events.GetOnComponentRemoved<T>()?.Invoke(entity, ref component);

        MoveEntitySlot(ref slot, srcChunk, dstChunk);

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void MoveEntitySlot(ref EntitySlot slot, ArchetypeChunk srcChunk, ArchetypeChunk dstChunk)
    {
        // Update slot
        if (srcChunk.Count == 1)
        {
            srcChunk.Clear();
        }
        else
        {
            srcChunk.RemoveAtSwapback(slot.EntityIndex, out var swappedEntity);
            ref var swappedEntitySlot = ref entityStorage.GetSlot(swappedEntity);
            swappedEntitySlot.EntityIndex = slot.EntityIndex;
        }

        slot.Archetype = dstChunk.Archetype;
        slot.ChunkIndex = dstChunk.Archetype.ChunkCount - 1;
        slot.EntityIndex = dstChunk.Count - 1;
    }

    public void SetComponent<T>(Entity entity, in T component)
        where T : unmanaged
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        slot.Archetype.SetComponent(ref slot, component);
    }

    public void AddComponent<T>(EntityQuery query, in T component = default)
        where T : unmanaged
    {
        ThrowIfDisposed();

        if (typeof(T) == typeof(Entity)) ThrowHelper.ThrowCannotAddEntityAsComponent();

        var componentType = ComponentRegistry.GetComponentTypeUnmanaged<T>();
        using var entitiesToUpdate = new PooledList<Entity>();

        // First pass: collect entities that need updating
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;
            if (archetype.HasComponent<T>()) continue; // Skip if already has component

            foreach (var chunk in archetype.Chunks)
            {
                var entities = chunk.GetEntities();
                for (int i = 0; i < entities.Length; i++)
                {
                    entitiesToUpdate.Add(entities[i]);
                }
            }
        }

        // Second pass: process each entity individually
        foreach (var entity in entitiesToUpdate.AsSpan())
        {
            // Call the original single-entity AddComponent method
            AddComponent<T>(entity, component);
        }

        query.DisposeIfNotPreserved();
    }

    public void AddComponent(EntityQuery query, ReadOnlySpan<ComponentType> componentTypes)
    {
        ThrowIfDisposed();

        using var entitiesToUpdate = new PooledList<(Entity Entity, Archetype NewArchetype)>();

        // First pass: collect entities and determine new archetypes
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;

            // Check if any of the components are missing
            bool needsUpdate = false;
            foreach (var componentType in componentTypes)
            {
                if (!archetype.HasComponent(componentType))
                {
                    needsUpdate = true;
                    break;
                }
            }

            if (!needsUpdate) continue;

            // Create new archetype with the additional components
            ReadOnlySpan<ComponentType> newComponents = [.. archetype.GetComponentTypes(), .. componentTypes];
            var newArchetype = CreateArchetype(newComponents);

            foreach (var chunk in archetype.Chunks)
            {
                var entities = chunk.GetEntities();
                for (int i = 0; i < entities.Length; i++)
                {
                    entitiesToUpdate.Add((entities[i], newArchetype));
                }
            }
        }

        // Second pass: move entities to new archetypes
        foreach (var (entity, newArchetype) in entitiesToUpdate.AsSpan())
        {
            ref var slot = ref entityStorage.GetSlot(entity);
            var srcChunk = slot.GetChunk();
            var dstChunk = newArchetype.GetOrCreateLastChunk();

            dstChunk.Add(entity);
            ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

            MoveEntitySlot(ref slot, srcChunk, dstChunk);

            foreach (var componentType in componentTypes)
            {
                events.GetCallComponentAddedHandler(componentType)?.Invoke(this, entity);
            }
        }

        query.DisposeIfNotPreserved();
    }

    /// <summary>
    /// Removes a component from all entities matching the specified query.
    /// </summary>
    public void RemoveComponent<T>(EntityQuery query)
        where T : unmanaged
    {
        ThrowIfDisposed();

        var componentType = ComponentRegistry.GetComponentTypeUnmanaged<T>();
        using var entitiesToUpdate = new PooledList<(Entity Entity, Archetype NewArchetype, T ComponentValue)>();
        using var managedComponentsToRemove = new PooledList<ManagedComponent<object>>();

        // First pass: collect entities and determine new archetypes
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;
            if (!archetype.HasComponent<T>()) continue; // Skip if doesn't have component

            // Create new archetype without the component
            using var newComponents = new PooledList<ComponentType>();
            foreach (var type in archetype.GetComponentTypes())
            {
                if (type != componentType) newComponents.Add(type);
            }

            var newArchetype = CreateArchetype(newComponents.AsSpan());

            foreach (var chunk in archetype.Chunks)
            {
                var entities = chunk.GetEntities();
                var componentArray = chunk.GetComponentArray<T>();

                for (int i = 0; i < entities.Length; i++)
                {
                    entitiesToUpdate.Add((entities[i], newArchetype, componentArray[i]));
                }
            }
        }

        // Second pass: move entities to new archetypes
        foreach (var (entity, newArchetype, componentValue) in entitiesToUpdate.AsSpan())
        {
            ref var slot = ref entityStorage.GetSlot(entity);
            var srcChunk = slot.GetChunk();
            var dstChunk = newArchetype.GetOrCreateLastChunk();

            dstChunk.Add(entity);
            ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

            MoveEntitySlot(ref slot, srcChunk, dstChunk);

            // Invoke event with the removed component value
            var removedComponentValue = componentValue;
            events.GetOnComponentRemoved<T>()?.Invoke(entity, ref removedComponentValue);
        }

        query.DisposeIfNotPreserved();
    }

    /// <summary>
    /// Sets the component value for all entities matching the specified query that already have the component.
    /// </summary>
    public void SetComponent<T>(EntityQuery query, in T component)
        where T : unmanaged
    {
        ThrowIfDisposed();

        // Update all entities that match the query and have the component
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;
            if (!archetype.HasComponent<T>()) continue; // Skip if doesn't have component

            foreach (var chunk in archetype.Chunks)
            {
                var componentArray = chunk.GetComponentArray<T>();

                for (int i = 0; i < chunk.Count; i++)
                {
                    componentArray[i] = component;
                }
            }
        }

        query.DisposeIfNotPreserved();
    }

    /// <summary>
    /// Removes multiple components from all entities matching the specified query.
    /// </summary>
    public void RemoveComponent(EntityQuery query, ReadOnlySpan<ComponentType> componentTypes)
    {
        ThrowIfDisposed();

        using var entitiesToUpdate = new PooledList<(Entity Entity, Archetype NewArchetype)>();
        using var managedComponentsToRemove = new PooledList<(ComponentType Type, ManagedComponent<object> Component)>();

        // Create bitset for removal once
        Span<byte> bitSet = stackalloc byte[ComponentRegistry.Count / 8 + 1];
        foreach (var type in componentTypes)
        {
            var byteIndex = type.Id / 8;
            var bitOffset = type.Id % 8;
            bitSet[byteIndex] |= (byte)(1 << bitOffset);
        }

        // First pass: collect entities and determine new archetypes
        foreach (var archetype in Archetypes)
        {
            if (!archetype.Match(query)) continue;

            // Check if any of the components exist
            bool hasAnyComponent = false;
            foreach (var componentType in componentTypes)
            {
                if (archetype.HasComponent(componentType))
                {
                    hasAnyComponent = true;
                    break;
                }
            }

            if (!hasAnyComponent) continue;

            // Create new archetype without the specified components
            using var newComponents = new PooledList<ComponentType>();
            foreach (var type in archetype.GetComponentTypes())
            {
                var byteIndex = type.Id / 8;
                var bitOffset = type.Id % 8;
                if ((bitSet[byteIndex] & (1 << bitOffset)) == 0)
                {
                    newComponents.Add(type);
                }
            }

            var newArchetype = CreateArchetype(newComponents.AsSpan());

            foreach (var chunk in archetype.Chunks)
            {
                var entities = chunk.GetEntities();
                for (int i = 0; i < entities.Length; i++)
                {
                    entitiesToUpdate.Add((entities[i], newArchetype));

                    // Collect managed components for cleanup
                    foreach (var type in componentTypes)
                    {
                        if (archetype.HasComponent(type) && type.IsManagedComponent)
                        {
                            var managedComponent = Unsafe.Add(ref Unsafe.As<byte, ManagedComponent<object>>(ref chunk.GetComponentReference(type)), i);
                            if (managedComponent.HasValue)
                            {
                                managedComponentsToRemove.Add((type, managedComponent));
                            }
                        }
                    }
                }
            }
        }

        // Second pass: move entities to new archetypes
        foreach (var (entity, newArchetype) in entitiesToUpdate.AsSpan())
        {
            ref var slot = ref entityStorage.GetSlot(entity);
            var srcChunk = slot.GetChunk();
            var dstChunk = newArchetype.GetOrCreateLastChunk();

            dstChunk.Add(entity);
            ArchetypeChunk.CopyTo(srcChunk, dstChunk, slot.EntityIndex, dstChunk.Count - 1);

            MoveEntitySlot(ref slot, srcChunk, dstChunk);

            // Invoke events for removed components
            foreach (var type in componentTypes)
            {
                if (slot.Archetype.HasComponent(type))
                {
                    events.GetCallComponentRemovedHandler(type)?.Invoke(this, entity);
                }
            }
        }

        // Clean up managed components
        foreach (var (type, component) in managedComponentsToRemove.AsSpan())
        {
            managedComponentStorage.RemoveAt(component.Index);
        }

        query.DisposeIfNotPreserved();
    }

    public bool HasComponent<T>(Entity entity)
        where T : unmanaged
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        return slot.Archetype.HasComponent<T>();
    }

    public bool TryGetComponent<T>(Entity entity, out T component)
        where T : unmanaged
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);

        if (slot.Archetype.HasComponent<T>())
        {
            component = slot.Archetype.UnsafeGetComponentRef<T>(ref slot);
            return true;
        }
        else
        {
            component = default;
            return false;
        }
    }

    public T GetComponent<T>(Entity entity)
        where T : unmanaged
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        return slot.Archetype.GetComponent<T>(ref slot);
    }

    internal bool AddComponentManaged<T>(Entity entity, T component)
        where T : class
    {
        ThrowIfDisposed();

        managedComponentStorage.Add(component, out var index);
        var reference = new ManagedComponent<T>(index);
        return AddComponent(entity, reference);
    }

    internal void SetComponentManaged<T>(Entity entity, T component)
        where T : class
    {
        ThrowIfDisposed();

        ref var slot = ref entityStorage.GetSlot(entity);
        slot.Archetype.SetComponentManaged(ref slot, component);
    }

    internal bool RemoveComponentManaged<T>(Entity entity)
        where T : class
    {
        ThrowIfDisposed();
        var success = RemoveComponent<ManagedComponent<T>>(entity, out var reference);

        if (success)
        {
            managedComponentStorage.RemoveAt(reference.Index);
        }

        return success;
    }

    internal bool TryGetComponentManaged<T>(Entity entity, [NotNullWhen(true)] out T? component)
        where T : class
    {
        ThrowIfDisposed();

        if (!TryGetComponent<ManagedComponent<T>>(entity, out var managedComponent))
        {
            component = default;
            return false;
        }

        component = managedComponentStorage.UnsafeGet<T>(managedComponent.Index)!;
        return true;
    }

    public bool HasComponent(Entity entity, Type type)
    {
        ThrowIfDisposed();
        ref var slot = ref entityStorage.GetSlot(entity);
        return slot.Archetype.HasComponent(type);
    }

    public Archetype CreateArchetype(ReadOnlySpan<ComponentType> types)
    {
        ThrowIfDisposed();

        // Fast duplicate check
        Span<byte> bitSet = stackalloc byte[ComponentRegistry.Count / 8 + 1];
        foreach (var type in types)
        {
            var byteIndex = type.Id / 8;
            var bitOffset = type.Id % 8;
            ref var bitSetRef = ref bitSet[byteIndex];

            if ((bitSetRef & (1 << bitOffset)) == 1)
            {
                ThrowHelper.ThrowArchetypeWithDuplicateComponents();
            }
            else
            {
                bitSetRef |= (byte)(1 << bitOffset);
            }
        }

        foreach (var archetype in archetypes.AsSpan())
        {
            if (archetype.GetComponentTypes().SequenceEqual(types))
            {
                return archetype;
            }
        }

        var newArchetype = new Archetype(managedComponentStorage, types.ToArray());
        archetypes.Add(newArchetype);

        return newArchetype;
    }

    public ReadOnlySpan<Archetype> Archetypes
    {
        get
        {
            ThrowIfDisposed();
            return archetypes.AsSpan();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public QueryArchetypeEnumerable QueryArchetypes()
    {
        ThrowIfDisposed();
        return new QueryArchetypeEnumerable(this, EntityQuerySource.Rent());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public QueryArchetypeEnumerable QueryArchetypes(EntityQuery query)
    {
        ThrowIfDisposed();

        if (query.IsPreserved)
        {
            var source = EntityQuerySource.Rent();
            query.GetQuerySource().CopyTo(source);
            return new QueryArchetypeEnumerable(this, source);
        }
        else
        {
            var source = query.GetQuerySource();
            query.Dispose();
            return new QueryArchetypeEnumerable(this, source);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public QueryChunkEnumerable QueryChunks()
    {
        ThrowIfDisposed();
        return new QueryChunkEnumerable(this, EntityQuerySource.Rent());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public QueryChunkEnumerable QueryChunks(EntityQuery query)
    {
        ThrowIfDisposed();

        if (query.IsPreserved)
        {
            var source = EntityQuerySource.Rent();
            query.GetQuerySource().CopyTo(source);
            return new QueryChunkEnumerable(this, source);
        }
        else
        {
            var source = query.GetQuerySource();
            query.Dispose();
            return new QueryChunkEnumerable(this, source);
        }
    }

    public IDisposable SubscribeOnEntityCreated(Action<Entity> handler)
    {
        events.OnEntityCreated += handler;
        return DisposableFactory.Create((world: this, handler), state =>
        {
            state.world.events.OnEntityCreated -= handler;
        });
    }

    public IDisposable SubscribeOnEntityDestoryed(Action<Entity> handler)
    {
        events.OnEntityDestroyed += handler;
        return DisposableFactory.Create((world: this, handler), state =>
        {
            state.world.events.OnEntityDestroyed -= handler;
        });
    }

    public IDisposable SubscribeOnComponentAdded<T>(ComponentEvent<T> handler)
        where T : unmanaged
    {
        static void CallHandler(World world, Entity entity)
        {
            ref var slot = ref world.entityStorage.GetSlot(entity);
            world.events.GetOnComponentAdded<T>()?.Invoke(entity, ref slot.Archetype.UnsafeGetComponentRef<T>(ref slot));
        }

        events.GetOnComponentAdded<T>() += handler;
        events.GetCallComponentAddedHandler(typeof(T)) += CallHandler;

        return DisposableFactory.Create((world: this, handler), state =>
        {
            state.world.events.GetOnComponentAdded<T>() -= handler;
            events.GetCallComponentAddedHandler(typeof(T)) -= CallHandler;
        });
    }

    internal IDisposable SubscribeOnComponentAddedManaged<T>(ComponentEvent<T> handler)
        where T : class
    {
        return SubscribeOnComponentAdded((Entity entity, ref ManagedComponent<T> componentReference) =>
        {
            var component = componentReference.HasValue ? managedComponentStorage.UnsafeGet<T>(componentReference.Index) : null;
            handler(entity, ref component!);
        });
    }

    public IDisposable SubscribeOnComponentRemoved<T>(ComponentEvent<T> handler)
        where T : unmanaged
    {
        static void CallHandler(World world, Entity entity)
        {
            ref var slot = ref world.entityStorage.GetSlot(entity);
            world.events.GetOnComponentRemoved<T>()?.Invoke(entity, ref slot.Archetype.UnsafeGetComponentRef<T>(ref slot));
        }

        events.GetOnComponentRemoved<T>() += handler;
        events.GetCallComponentRemovedHandler(typeof(T)) += CallHandler;

        return DisposableFactory.Create((world: this, handler), state =>
        {
            state.world.events.GetOnComponentRemoved<T>() -= handler;
            events.GetCallComponentRemovedHandler(typeof(T)) -= CallHandler;
        });
    }

    internal IDisposable SubscribeOnComponentRemovedManaged<T>(ComponentEvent<T> handler)
        where T : class
    {
        return SubscribeOnComponentRemoved((Entity entity, ref ManagedComponent<T> componentReference) =>
        {
            var component = componentReference.HasValue ? managedComponentStorage.UnsafeGet<T>(componentReference.Index) : null;
            handler(entity, ref component!);
        });
    }

    public void Dispose()
    {
        ThrowIfDisposed();

        managedComponentStorage.Dispose();
        isDisposed = true;

        var span = worlds.AsSpan();
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] == this)
            {
                worlds.RemoveAtSwapback(i);
                break;
            }
        }
    }

    void ThrowIfDisposed()
    {
        if (isDisposed) throw new ObjectDisposedException(nameof(World));
    }
}