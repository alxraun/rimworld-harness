# Third-party notices

RimWorldHarness is distributed as a self-contained executable that bundles the
components below. All of them are released under the MIT License, reproduced at the
end of this file. Versions are the ones pinned in the repository at the time of a
release.

| Component | Version | Used for | Copyright (verbatim) | Source of the notice |
|---|---|---|---|---|
| .NET Runtime (`Microsoft.NETCore.App`) | 10.0.x | self-contained host executable | Copyright (c) .NET Foundation and Contributors | LICENSE.TXT in every `Microsoft.NETCore.App.Runtime.<rid>` runtime pack |
| Microsoft.CodeAnalysis.CSharp and Microsoft.CodeAnalysis.CSharp.Scripting (Roslyn) | 5.0.0 | compiling `rwh exec` scripts inside the game | Copyright (c) .NET Foundation and Contributors | <https://github.com/dotnet/roslyn/blob/main/License.txt> |
| YamlDotNet | 18.1.2 | reading `rwh.yaml` | Copyright (c) 2008, 2009, 2010, 2011, 2012, 2013, 2014 Antoine Aubry and contributors | <https://github.com/aaubry/YamlDotNet/blob/v18.1.2/LICENSE.txt> |

The copyright lines above are copied verbatim; the MIT license text reproduced below is
the same canonical text in all three sources (checked against the runtime pack's
LICENSE.TXT). When a version in this table changes, re-read the source at the new
version and update the line.

The .NET Runtime and Roslyn ship their own notices for code they embed; they are
available with the respective projects and should travel with a redistribution:

- .NET Runtime: THIRD-PARTY-NOTICES.TXT in every runtime pack, e.g.
  <https://github.com/dotnet/runtime/blob/release/10.0/docs/third-party-notices.md>
- Roslyn: ThirdPartyNotices.rtf in every NuGet package, e.g.
  <https://github.com/dotnet/roslyn/blob/main/ThirdPartyNotices.rtf>

`Krafs.Rimworld.Ref` (reference assemblies of RimWorld) is used at build time only
and is not part of any distributed artifact. RimWorld is a trademark of Ludeon
Studios. RimWorldHarness is not affiliated with or endorsed by Ludeon Studios.

## The MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of
the Software, and to permit persons to whom the Software is furnished to do so,
subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS
FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER
IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN
CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
