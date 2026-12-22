namespace DirectPartySync.Application;

internal interface IPackageTransport
{
    void Create(string archive, Plan plan, IReadOnlyDictionary<string, string> assets, CancellationToken stop);
    Task Receive(Stream wire, string destination, string gameBuild, IReadOnlyCollection<string> reusable,
        IProgress<(long Bytes, long Total, Msg Status)>? progress,
        Func<Plan, IReadOnlySet<string>, long, CancellationToken, Task<DownloadChoice>> approve, CancellationToken stop);
    IStagedPackage Stage(string archive, string folder, string gameBuild, CancellationToken stop);
}
