MIT License

Copyright (c) 2026 KONOK-A

Maintained by Kano. The original copyright notices remain unchanged.

The MIT terms below cover YLFramework and the following source portions.
These credits identify code origins, not external SDK requirements.

- XFGameFramework / XFABManager and adapted modules:
  Copyright (c) 2021 弦小风;
  Copyright (c) 2024-2025 弦风课堂.
- JSONObject: Copyright (c) 2010-2019 Matt Schoen.
- SharpZipLib: Copyright (c) 2000-2018 SharpZipLib Contributors.
- BouncyCastle.Cryptography: Copyright (c) 2000-2026 The Legion of the
  Bouncy Castle Inc.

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

## Other Licenses

- The Editor uses icons from [Lucide 1.96.0](https://github.com/lucide-icons/lucide/tree/1.96.0)
  under the ISC license, including icons derived from Feather under the MIT
  license. See the [copyright notices, icon list and licenses](Editor/Licenses/Lucide-LICENSE.txt).

- Older versions bundled BouncyCastle.Cryptography under the retained Bouncy
  Castle copyright and MIT terms above. The current main package does not
  include that binary. Its historical provenance is preserved in
  [BouncyCastle SOURCE](Plugins/BouncyCastle/SOURCE.txt).
- MiniExcel is not included in or required by this main package. The optional
  `com.kano.ylframework.excel` package supplies MiniExcel under Apache-2.0,
  Copyright (c) 2021 LIN, WEI-HAN, with its own
  [full license](../com.kano.ylframework.excel/Editor/Licenses/MiniExcel-LICENSE.txt)
  and [attribution](../com.kano.ylframework.excel/Editor/Licenses/MiniExcel-ATTRIBUTION.txt).

- External dependencies (Newtonsoft.Json, DOTween, HybridCLR and dnlib) retain their
  own licenses; this file does not relicense them.
- Unity APIs, including GraphView, remain subject to Unity's terms.

Sibling-package links describe the source repository layout. In an installed
project, open each selected package's actual resolved directory for its notices;
do not assume hashed PackageCache directories have the same sibling names.
