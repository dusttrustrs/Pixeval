// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using Pixeval.Utilities;

namespace Pixeval.Models.Extensions;

/// <summary>
/// Allows platform heads (such as iOS) to register built-in in-process extension hosts.
/// </summary>
public static class PlatformExtensionRegistrar
{
    public static Action<ExtensionService, FileLogger>? RegisterBuiltInHosts { get; set; }
}
