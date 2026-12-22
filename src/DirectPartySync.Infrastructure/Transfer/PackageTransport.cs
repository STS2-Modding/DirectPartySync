namespace DirectPartySync.Infrastructure;

internal sealed class PackageTransport : IPackageTransport
{
    public void Create(string archive, Plan plan, IReadOnlyDictionary<string, string> assets, CancellationToken stop) =>
        Package.Create(archive, plan, assets, stop);

    public Task Receive(Stream wire, string destination, string gameBuild, IReadOnlyCollection<string> reusable,
        IProgress<(long Bytes, long Total, Msg Status)>? progress,
        Func<Plan, IReadOnlySet<string>, long, CancellationToken, Task<DownloadChoice>> approve, CancellationToken stop) =>
        Transfer.Receive(wire, destination, gameBuild, reusable, progress, approve, stop);

    public IStagedPackage Stage(string archive, string folder, string gameBuild, CancellationToken stop) =>
        Package.Stage(archive, folder, gameBuild, stop);
}
