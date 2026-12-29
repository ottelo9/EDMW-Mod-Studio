using System.Net;
using EDMWMapDesigner.Civilizations;
using EDMWMapDesigner.Networking;

namespace EDMWMapDesigner.Generation;

internal sealed record ModLanOffer(ModSharePackage Package, string SenderAddress);

/// <summary>Sends mods to other PCs in the local network. They are not offered online, because a mod may contain files
/// that its owner must not distribute.</summary>
internal sealed class ModLanTransfer(Func<ModLanOffer, CancellationToken, Task<CivilizationLanDecision>> onOffer,
    string? displayName = null, int port = ModLanTransfer.DefaultPort, int discoveryPort = ModLanTransfer.DefaultDiscoveryPort, IPAddress? bindAddress = null) : IDisposable
{
    public const int DefaultPort = 42823;
    public const int DefaultDiscoveryPort = 42824;
    private readonly DataLanTransfer<ModSharePackage, ModLanOffer> _transport = new(onOffer, package => package.Archive, ModLibrary.DecodeShare,
        (package, sender, _) => new(package, sender), "EDMWMOD1", 1, ModLibrary.MaximumShareBytes, displayName, port, discoveryPort, bindAddress);

    public int Port => _transport.Port;
    public void Start() => _transport.Start();
    public void Dispose() => _transport.Dispose();
    public Task<IReadOnlyList<CivilizationLanPeer>> DiscoverAsync(CancellationToken cancellationToken) => _transport.DiscoverAsync(null, cancellationToken);
    public Task<CivilizationLanResult> SendAsync(ModSharePackage package, CivilizationLanPeer peer,
        Action<CivilizationLanProgress>? progress = null, CancellationToken cancellationToken = default) => _transport.SendAsync(package, peer, progress, cancellationToken);
}
