namespace Keynova.Application.Instance;

/// <summary>
/// Ensures one Keynova process per user. The first process becomes primary and listens for requests;
/// later invocations forward their request to it and exit.
/// </summary>
public interface ISingleInstanceService : IAsyncDisposable
{
    bool IsPrimary { get; }

    /// <summary>Starts accepting requests from other Keynova invocations (primary only).</summary>
    void StartListening(Func<InstanceRequest, CancellationToken, Task<InstanceReply>> handler);
}
