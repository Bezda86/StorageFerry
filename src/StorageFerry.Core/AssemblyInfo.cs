// Copyright (C) 2026 Bezda86
// SPDX-License-Identifier: GPL-3.0-only WITH GPL-3.0-linking-exception

using System.Runtime.InteropServices;

// The libraries of Windows are loaded only from System32, never from the folder of the application or from the current
// folder (docs/bezpecnost.md, finding 7). The build watches over it by the rule CA5392 (Directory.Build.props).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
