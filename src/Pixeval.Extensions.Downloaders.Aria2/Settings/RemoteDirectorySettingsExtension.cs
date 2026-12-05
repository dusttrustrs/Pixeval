using System.Runtime.InteropServices.Marshalling;
using FluentIcons.Common;
using Pixeval.Extensions.Downloaders.Aria2.Downloaders;
using Pixeval.Extensions.Downloaders.Aria2.Strings;
using Pixeval.Extensions.SDK.Settings;

namespace Pixeval.Extensions.Downloaders.Aria2.Settings;

[GeneratedComClass]
public partial class RemoteDirectorySettingsExtension : StringSettingsExtensionBase
{
    public override string DefaultValue => "";

    public override void OnValueChanged(string value)
    {
        Aria2ImageDownloaderExtension.Aria2Client.RemoteDirectory = value;
    }

    public override string Placeholder => Resource.RemoteDirectorySettingsPlaceholder;

    public override Symbol Icon => Symbol.Folder;

    public override string Label => Resource.RemoteDirectorySettingsLabel;

    public override string Description => Resource.RemoteDirectorySettingsDescription;

    public override string Token => "RemoteDirectory";
}
