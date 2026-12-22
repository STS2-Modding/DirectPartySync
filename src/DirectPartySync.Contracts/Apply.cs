namespace DirectPartySync.Contracts;

/// <summary>The right to change something during one operation. It ends on failure, timeout, cancellation or the end
/// of the session; a late <see cref="Commit"/> throws and changes nothing.</summary>
public interface IApplyScope
{
    CancellationToken Token { get; }
    IPluginFiles Files { get; }
    void Commit(Action change);
}

public sealed class OperationRevokedException() : InvalidOperationException("This operation has ended.");
