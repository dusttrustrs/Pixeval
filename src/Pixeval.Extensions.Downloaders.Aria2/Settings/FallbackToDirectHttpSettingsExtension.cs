using System;
using System.Runtime.InteropServices.Marshalling;
using FluentIcons.Common;
using Pixeval.Extensions.Downloaders.Aria2.Downloaders;
using Pixeval.Extensions.Downloaders.Aria2.Strings;
using Pixeval.Extensions.SDK.Settings;

namespace Pixeval.Extensions.Downloaders.Aria2.Settings;

[GeneratedComClass]
public partial class FallbackToDirectHttpSettingsExtension : BoolSettingsExtensionBase
{
    public override bool DefaultValue => OperatingSystem.IsIOS();

    public override void OnValueChanged(bool value)
    {
        Aria2ImageDownloaderExtension.Aria2Client.FallbackToDirectHttp = value;
    }

    public override Symbol Icon => Symbol.ArrowDownload;

    public override string Label => Resource.FallbackToDirectHttpSettingsLabel;

    public override string Description => Resource.FallbackToDirectHttpSettingsDescription;

    public override string Token => "FallbackToDirectHttp";
}
