// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Text.RegularExpressions;

namespace StorageFerry.Tests.TestSupport;

/// <summary>Placeholders of composite format strings: {0}, {1:HH:mm}, {2,5}. Escaped braces {{ and }} are plain text.</summary>
internal static partial class FormatPlaceholders
{
    [GeneratedRegex(@"\{\d+(,-?\d+)?(:[^{}]*)?\}")]
    public static partial Regex Pattern();
}
