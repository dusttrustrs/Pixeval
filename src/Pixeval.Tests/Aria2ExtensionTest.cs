using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Pixeval.Extensions.Common.Downloaders;
using Pixeval.Extensions.Common.Settings;
using Pixeval.Extensions.Downloaders.Aria2;
using Pixeval.Extensions.Downloaders.Aria2.Downloaders;
using Pixeval.Extensions.Downloaders.Aria2.Settings;

namespace Pixeval.Tests;

[TestClass]
[DoNotParallelize]
public sealed class Aria2ExtensionTest
{
    [TestMethod]
    public void ExtensionsHostCurrent_ExposesExpectedMetadataAndExtensions()
    {
        var host = ExtensionsHost.Current;

        Assert.IsFalse(string.IsNullOrWhiteSpace(host.ExtensionName));
        Assert.IsFalse(string.IsNullOrWhiteSpace(host.AuthorName));
        Assert.AreEqual("1.1.0", host.Version);
        Assert.IsNotNull(host.Icon);
        Assert.IsTrue(host.Icon.Length > 8);

        var downloaders = host.Extensions.OfType<IDownloaderExtension>().ToArray();
        Assert.HasCount(1, downloaders);

        var settings = host.Extensions.OfType<ISettingsExtension>().ToArray();
        Assert.HasCount(6, settings);
        CollectionAssert.Contains(settings.Select(static s => s.Token).ToArray(), "RemoteDirectory");
        CollectionAssert.Contains(settings.Select(static s => s.Token).ToArray(), "FallbackToDirectHttp");
    }

    [TestMethod]
    [DataRow("192.168.1.2:6800/", "http://192.168.1.2:6800")]
    [DataRow("https://aria2.example.com/jsonrpc/", "https://aria2.example.com/jsonrpc")]
    [DataRow("", "http://localhost:6800")]
    [DataRow("   ", "http://localhost:6800")]
    public void Aria2Client_EndPointNormalizesInput(string input, string expected)
    {
        using var client = new Aria2Client { EndPoint = input };
        Assert.AreEqual(expected, client.EndPoint);
    }

    [TestMethod]
    public void SettingsExtensions_PropagateValuesToSharedAria2Client()
    {
        var client = Aria2ImageDownloaderExtension.Aria2Client;
        var prevEndpoint = client.EndPoint;
        var prevRemoteDir = client.RemoteDirectory;
        var prevFallback = client.FallbackToDirectHttp;

        try
        {
            var endpointSetting = new EndPointSettingsExtension();
            endpointSetting.OnValueChanged("10.0.0.5:6800/");
            Assert.AreEqual("http://10.0.0.5:6800", client.EndPoint);

            var remoteDirSetting = new RemoteDirectorySettingsExtension();
            remoteDirSetting.OnValueChanged("/downloads/pixeval");
            Assert.AreEqual("/downloads/pixeval", client.RemoteDirectory);

            var fallbackSetting = new FallbackToDirectHttpSettingsExtension();
            fallbackSetting.OnValueChanged(false);
            Assert.IsFalse(client.FallbackToDirectHttp);
            fallbackSetting.OnValueChanged(true);
            Assert.IsTrue(client.FallbackToDirectHttp);
        }
        finally
        {
            client.EndPoint = prevEndpoint;
            client.RemoteDirectory = prevRemoteDir;
            client.FallbackToDirectHttp = prevFallback;
        }
    }
}
