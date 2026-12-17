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

    /// <summary>
    /// Called when Keynova begins to quit: new requests are turned away, so whoever sends one waits for this process
    /// to end and takes over instead of handing its request to a Keynova that can no longer carry it out. Requests
    /// already being handled still get their reply.
    /// </summary>
    void StopAccepting();
}
