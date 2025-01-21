namespace Barrage.Tests;

public class WorldTests
{
    World world = default!;

    [SetUp]
    public void SetUp()
    {
        world = World.Create();
    }

    [TearDown]
    public void TearDown()
    {
        world.Dispose();
    }

    [Test]
    public void Test_CreateEntity_1()
    {
        for (int i = 0; i < 100; i++)
        {
            var entity = world.CreateEntity();
            Assert.IsTrue(world.Exists(entity));
            world.DestroyEntity(entity);
            Assert.IsFalse(world.Exists(entity));
        }
    }

    [Test]
    public void Test_CreateEntity_2()
    {
        for (int j = 0; j < 10; j++)
        {
            var entities = Enumerable.Range(0, 100)
                .Select(_ => world.CreateEntity())
                .ToArray();

            for (int i = 0; i < entities.Length; i++)
            {
                var entity = entities[i];
                Assert.IsTrue(world.Exists(entity));
                world.DestroyEntity(entity);
                Assert.IsFalse(world.Exists(entity));
            }
        }
    }

    [Test]
    public void Test_SetComponent_Unmanaged()
    {
        var entity = world.CreateEntity([typeof(TestComponent)]);
        world.SetComponent(entity, new TestComponent() { Value = 10 });

        Assert.That(world.GetComponent<TestComponent>(entity).Value, Is.EqualTo(10));
    }

    [Test]
    public void Test_SetComponent_Unmanaged_NonGeneric()
    {
        var entity = world.CreateEntity([typeof(TestComponent)]);
        world.SetComponent(entity, (object)new TestComponent() { Value = 10 });

        Assert.That(world.GetComponent<TestComponent>(entity).Value, Is.EqualTo(10));
        Assert.That(((TestComponent)world.GetComponent(entity, typeof(TestComponent))).Value, Is.EqualTo(10));
    }

    [Test]
    public void Test_SetComponent_Managed()
    {
        var entity = world.CreateEntity([typeof(TestManagedComponent)]);
        world.SetComponent(entity, new TestManagedComponent() { Value = "foo" });

        Assert.That(world.GetComponent<TestManagedComponent>(entity).Value, Is.EqualTo("foo"));
    }

    [Test]
    public void Test_SetComponent_Managed_NonGeneric()
    {
        var entity = world.CreateEntity([typeof(TestManagedComponent)]);
        world.SetComponent(entity, (object)new TestManagedComponent() { Value = "foo" });

        Assert.That(world.GetComponent<TestManagedComponent>(entity).Value, Is.EqualTo("foo"));
        Assert.That(((TestManagedComponent)world.GetComponent(entity, typeof(TestManagedComponent))).Value, Is.EqualTo("foo"));
    }

    [Test]
    public void Test_AddComponent_Single_Unmanaged()
    {
        var entity = world.CreateEntity();

        var success = world.AddComponent(entity, new TestComponent() { Value = 10 });
        Assert.That(success);

        var a = world.GetComponent<TestComponent>(entity);
        Assert.That(a.Value, Is.EqualTo(10));
    }

    [Test]
    public void Test_AddComponent_Single_Unmanaged_NonGeneric()
    {
        var entity = world.CreateEntity();

        var success = world.AddComponent(entity, (object)new TestComponent() { Value = 10 });
        Assert.That(success);

        var a = world.GetComponent<TestComponent>(entity);
        Assert.That(a.Value, Is.EqualTo(10));
    }

    [Test]
    public void Test_AddComponent_Single_Managed()
    {
        var entity = world.CreateEntity();

        var success = world.AddComponent(entity, new TestManagedComponent() { Value = "Foo" });
        Assert.That(success);

        var a = world.GetComponent<TestManagedComponent>(entity);
        Assert.That(a.Value, Is.EqualTo("Foo"));
    }

    [Test]
    public void Test_AddComponent_Single_Managed_NonGeneric()
    {
        var entity = world.CreateEntity();

        var success = world.AddComponent(entity, (object)new TestManagedComponent() { Value = "Foo" });
        Assert.That(success);

        var a = world.GetComponent<TestManagedComponent>(entity);
        Assert.That(a.Value, Is.EqualTo("Foo"));
    }

    [Test]
    public void Test_AddComponent_Multiple()
    {
        var entity = world.CreateEntity();

        world.AddComponent(entity, [typeof(TestComponent), typeof(TestManagedComponent)]);
        Assert.That(world.HasComponent<TestComponent>(entity), Is.True);
        Assert.That(world.HasComponent<TestManagedComponent>(entity), Is.True);
    }
    
    [Test]
    public void Test_RemoveComponent_Single_Unmanaged()
    {
        var entity = world.CreateEntity([typeof(TestComponent)]);

        var success = world.RemoveComponent<TestComponent>(entity);
        Assert.That(success);
        Assert.That(world.HasComponent<TestComponent>(entity), Is.False);
    }

    [Test]
    public void Test_RemoveComponent_Single_Unmanaged_NonGeneric()
    {
        var entity = world.CreateEntity([typeof(TestComponent)]);

        var success = world.RemoveComponent(entity, typeof(TestComponent));
        Assert.That(success);
        Assert.That(world.HasComponent<TestComponent>(entity), Is.False);
    }

    [Test]
    public void Test_RemoveComponent_Single_Managed()
    {
        var entity = world.CreateEntity([typeof(TestManagedComponent)]);
        var component = new TestManagedComponent();
        world.SetComponent(entity, component);

        var success = world.RemoveComponent<TestManagedComponent>(entity);
        Assert.That(success);
        Assert.That(world.HasComponent<TestManagedComponent>(entity), Is.False);

        Assert.That(component.IsDisposed);
    }

    [Test]
    public void Test_RemoveComponent_Single_Managed_NonGeneric()
    {
        var entity = world.CreateEntity([typeof(TestManagedComponent)]);
        var component = new TestManagedComponent();
        world.SetComponent(entity, component);

        var success = world.RemoveComponent(entity, typeof(TestManagedComponent));
        Assert.That(success);
        Assert.That(world.HasComponent<TestManagedComponent>(entity), Is.False);

        Assert.That(component.IsDisposed);
    }

    [Test]
    public void Test_RemoveComponent_Multiple()
    {
        var entity = world.CreateEntity([typeof(TestComponent), typeof(TestManagedComponent)]);
        var component = new TestManagedComponent();
        world.SetComponent(entity, component);

        var success = world.RemoveComponent<TestComponent>(entity);
        Assert.That(success);
        Assert.That(world.HasComponent<TestComponent>(entity), Is.False);
    }
}