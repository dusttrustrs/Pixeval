// Copyright (c) Pixeval.Extensions.Downloaders.Aria2.
// Licensed under the GPL v3 License.

using System.Runtime.InteropServices.Marshalling;
using Pixeval.Extensions.Common;
using Pixeval.Extensions.SDK.Downloaders;

namespace Pixeval.Extensions.Downloaders.Aria2.Downloaders;

[GeneratedComClass]
public partial class Aria2ImageDownloaderExtension : DownloaderExtensionBase
{
    private static Aria2Client? _Aria2Client;

    public static Aria2Client Aria2Client => _Aria2Client ??= new Aria2Client();

    public override void OnExtensionLoaded()
    {
        _Aria2Client ??= new Aria2Client();
    }

    public override void OnExtensionUnloaded()
    {
        _Aria2Client?.Dispose();
        _Aria2Client = null;
    }

    public override void Download(IProgressNotifier notifier, string uri, string destination)
    {
        _ = Aria2Client.DownloadAsync(notifier, uri, destination);
    }
}
