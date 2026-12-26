# Third-party notices

The code of SE2 Decal Studio is under the MIT licence, see `LICENSE`. The parts below are the work of others and keep
their own licences. All of them may be passed on, also for free downloads like this one.

| Part | Where it is | Licence |
|---|---|---|
| Harmony 2.3.6 | `0Harmony.dll` | MIT |
| MonoMod.Core, MonoMod.Utils, MonoMod.ILHelpers, MonoMod.Backports | inside `0Harmony.dll` | MIT |
| Mono.Cecil, with Microsoft CCI | inside `0Harmony.dll` | MIT |
| Iced | inside `0Harmony.dll` | MIT |
| Parts of .NET | inside `0Harmony.dll` | MIT |
| Material Design Icons 7.4.47 | inside `SE2DecalStudio.dll` | Apache 2.0 |
| SE2Core and the launcher scripts | inside `SE2DecalStudio.dll`, `launch.*`, `find-game.ps1` | MIT |

## Harmony and what it contains

`0Harmony.dll` is the unchanged file from the NuGet package [Lib.Harmony 2.3.6](https://github.com/pardeike/Harmony).
Its author built the other projects into it.

- **Harmony**: Copyright (c) 2017 Andreas Pardeike (see also `0Harmony-LICENSE.txt`)
- **[MonoMod](https://github.com/MonoMod/MonoMod)**: Copyright (c) 2015 - 2020 0x0ade; Copyright 2025 0x0ade, DaNike
- **[MonoMod.Backports](https://github.com/MonoMod/MonoMod.Backports)**: Copyright (c) 2026 MonoMod
- **[Mono.Cecil](https://github.com/jbevain/cecil)**: Copyright (c) 2008 - 2015 Jb Evain; Copyright (c) 2008 - 2011 Novell, Inc.
- **Microsoft CCI**, inside Mono.Cecil: Copyright (c) Microsoft. All rights reserved. Licensed under the MIT license.
- **[Iced](https://github.com/icedland/iced)**: Copyright (C) 2018-present iced project and contributors
- **[.NET](https://github.com/dotnet/runtime)**: Copyright (c) .NET Foundation and Contributors

## SE2Core and launcher scripts

From the [SE2 prototype skill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill), the launcher scripts with changes:
Copyright (c) 2026 Keen Software House s.r.o.

## The MIT licence

It applies to each of the projects above, with its own copyright line:

> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
> documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
> rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
> persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
> Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
> WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
> COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
> OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## Material Design Icons - Apache License 2.0

The icons in Decal Studio are [Material Design Icons](https://pictogrammers.com/library/mdi/) 7.4.47 by Pictogrammers.
Their notice is in `icons-LICENSE.txt`, the licence in `Apache-2.0.txt`.

Changed for Decal Studio: all icons were put into one packed list; brand logos and withdrawn icons were left out. The
shapes were not changed.

## Space Engineers 2

Space Engineers 2 is a product of Keen Software House. SE2 Decal Studio is an unofficial community plugin and is not
affiliated with or endorsed by Keen Software House. No files of the game are included. The plugin uses the libraries of
the game that is installed on your PC, among them ImageSharp and Avalonia.
