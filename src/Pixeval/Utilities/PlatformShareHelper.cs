// Copyright (c) Pixeval.
// Licensed under the GPL-3.0 License.

using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pixeval.Utilities;

/// <summary>
/// Provides a platform-registered hook for presenting the native OS share sheet for local files or directories.
/// </summary>
public static class PlatformShareHelper
{
    public static Func<IReadOnlyList<string>, Task<bool>>? SharePathsAsync { get; set; }

    public static bool IsNativeShareSupported => SharePathsAsync is not null;

    public static Task<bool> SharePathAsync(string path) =>
        SharePathsAsync is { } shareAsync && !string.IsNullOrWhiteSpace(path)
            ? shareAsync([path])
            : Task.FromResult(false);
}
