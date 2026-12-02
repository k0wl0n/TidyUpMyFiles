# Third-party notices

## Yams 6.2.2 (macOS dependency, pinned in `macos/Package.resolved`)

https://github.com/jpsim/Yams — used unmodified to read and write `rules.yaml`.

```
The MIT License (MIT)

Copyright (c) 2016 JP Simard.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Windows dependencies (pinned in `windows/Directory.Packages.props` and the `packages.lock.json` files)

Used unmodified and shipped inside the Windows download. Each package's licence text comes with its NuGet
package.

| Package | Version | Licence | Used for |
| --- | --- | --- | --- |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) — Copyright (c) Antoine Aubry and contributors | 18.1.0 | MIT | reading and writing `rules.yaml` |
| [Microsoft.Data.Sqlite](https://learn.microsoft.com/dotnet/standard/data/sqlite/) — Copyright (c) Microsoft Corporation | 10.0.15 | MIT | the activity and undo store |
| [SQLitePCLRaw](https://github.com/ericsink/SQLitePCL.raw) (core, bundle_e_sqlite3, provider and lib) — Copyright 2014-2024 SourceGear, LLC | 2.1.13 | Apache-2.0 | connects Microsoft.Data.Sqlite to the bundled SQLite; SQLite itself is in the public domain |
| [PdfPig](https://github.com/UglyToad/PdfPig) — UglyToad | 0.1.16 | Apache-2.0 | reading text from PDFs for the `contents` condition |

The MIT licence text is the same as the one shown for Yams above (with each package's own copyright line).
The Apache-2.0 licence is at https://www.apache.org/licenses/LICENSE-2.0.

## TidyUpMyFiles 1.0.0 (PyPI, MIT) — consulted for ideas only

Its source was read as an idea reference. No code was copied or adapted. A few default values
were compared with it (Smart Trash 30 days / 10 GB, ignoring `.temp` files and `Thumbs.db`). Its license notice, for completeness:

```
MIT License

Copyright (c) 2026 TidyUpMyFiles Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

