// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;

// Every report of this kind in the library is about writing JSON values, and a built game keeps JSON reflection on
// (templates/sdk/xge.Player.props). tools/verify/xgPlayerVerify runs that code in a NativeAOT game.
[assembly: UnconditionalSuppressMessage("AOT", "IL3050", Scope = "module")]
