namespace SmartUndercutBot.Services;

/// <summary>
/// Undo steps for a start-up that may fail half way and a shutdown that must finish.
///
/// Steps run newest first, each on its own: one that throws is reported and the rest
/// still run. A plain chain of Dispose calls left event handlers and windows behind
/// after the first exception.
/// </summary>
public sealed class CleanupStack
{
    private readonly Stack<(string Name, Action Undo)> steps = new();

    public int Count => steps.Count;

    /// <summary>Register a finished start-up step together with how to undo it.</summary>
    public void Add(string name, Action undo)
    {
        ArgumentNullException.ThrowIfNull(undo);
        steps.Push((name, undo));
    }

    /// <summary>Register something that has to be disposed, and hand it back.</summary>
    public T Track<T>(T disposable) where T : IDisposable
    {
        Add(typeof(T).Name, disposable.Dispose);
        return disposable;
    }

    /// <summary>Undo everything registered so far, newest first. Safe to call twice.</summary>
    public void Run(Action<string, Exception>? onError = null)
    {
        while (steps.TryPop(out var step))
        {
            try
            {
                step.Undo();
            }
            catch (Exception ex)
            {
                onError?.Invoke(step.Name, ex);
            }
        }
    }
}
