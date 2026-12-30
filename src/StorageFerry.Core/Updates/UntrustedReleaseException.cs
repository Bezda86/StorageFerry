// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

namespace StorageFerry.Core.Updates;

/// <summary>
/// The list of releases or a downloaded package is not what the author signed (CLAUDE.md, rule 14): nothing is downloaded
/// or started. The message is for the user.
/// </summary>
public sealed class UntrustedReleaseException(string message) : Exception(message);
