# 第三方组件声明（THIRD-PARTY NOTICES）

本产品包含以下第三方开源组件的代码。依其许可条款，现保留版权声明与许可全文如下。

---

## maiyulao-cad（卖鱼佬看图王）v11.7.0

- 来源：https://github.com/daugf2527/maiyulao-cad
- 取码基线：tag `v11.7.0`（commit `e0c34b0`），MIT 许可
- 引入文件（移植至 C#）：
  - `rust/crates/cad-kernel/src/scale_context.rs` → `src/CadAgent.Core/Cad/ScaleContext.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchBitReader.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchStringStream.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchTextCodec.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchInlineScan.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchPointScan.cs`（含 `rust/crates/cad-kernel/src/curves/bulge.rs`、`curves/policy.rs`、`curves/shallow.rs` 的弧细分助手移植，同基线）
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchDimension2.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchBinaryDecoder.cs`
  - `rust/cadpeek_rs/src/domains/tarch.rs` → `src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs`（含 `rust/crates/cad-enablers/src/enablers_impl.rs` ≈26-33 `is_tarch_class_name` 判别口径移植，同基线）
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `tests/CadAgent.Core.Tests/Tarch/TchTestBitWriter.cs`（测试助手 `tests::BitWriter` 移植，同基线）
- 后续（如按取码清单继续引入 tarch_binary / dim_audit / shx_font 等，须在本文件追加对应条目）

```
MIT License

Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors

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

---

## ACadSharp 3.8.35

- 来源：https://github.com/DomCR/ACadSharp
- 取码基线：tag `v3.8.35`（commit `90c6f87`），MIT 许可（含子模块 CSUtilities @ `a6505ab`）
- 引入文件（vendor 源码）：
  - `src/ACadSharp/` → `src/third-party/ACadSharp/ACadSharp/`
  - `src/CSUtilities/` → `src/third-party/ACadSharp/CSUtilities/`
  - `src/ACadSharp.snk` → `src/third-party/ACadSharp/ACadSharp.snk`
  - `LICENSE` → `src/third-party/ACadSharp/LICENSE`
- 注：版权年以 vendored 上游 `LICENSE` 原文为准（2021）；子模块 CSUtilities `LICENSE` 原文为 2020。上游 `ACadSharp.csproj` 的 `<Copyright>` 标 2026，与 LICENSE 原文年份不一致（上游不一致，如实记录，不改 LICENSE 原文）。

```
MIT License

Copyright (c) 2021 Albert Domenech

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
