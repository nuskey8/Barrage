namespace Barrage.Tests;

public record struct TestComponent
{
    public int Value;
}

public record TestManagedComponent : IDisposable
{
    public string Value = "";

    bool isDisposed;

    public bool IsDisposed => isDisposed;

    public void Dispose()
    {
        isDisposed = true;
    }
}