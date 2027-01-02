# AutoCAD 适配器真机验证协议（工作环境执行）

> 状态：开发机无 AutoCAD（孤儿 ProgID 注册，CLSID {363E5B47-885D-44C3-89EB-A2AB2129B57E}
> 无 LocalServer32）。AcadRuntime 已实现但 **CompatibleUnverified**。
> 本协议在工作环境（实装 AutoCAD 2024-2026）执行，产出 Verified 升级证据。

> **更正注记（2026-11-23，追加式，上文旧状态保留存档）**：本机已实装 AutoCAD 2014
> （R19.1.18.0.0，chs profile）+ 天正电气 5.0。注册态已核实有效：
> HKCR\AutoCAD.Application → CLSID {BD0DEB94-63DB-4392-9420-6EEE05094B1F} →
> LocalServer32 = `C:\Program Files\Autodesk\AutoCAD 2014\acad.exe /Automation`
> （64 位视图，acad.exe PE Machine=0x8664）——头部"孤儿 ProgID 无 LocalServer32"描述已过时。
> 但真机验证 **BLOCKED**：HKCU\Software\Microsoft\Windows NT\CurrentVersion\
> AppCompatFlags\Layers 存在 `acad.exe : RUNASADMIN` 兼容层（用户/安装器设置），
> 强制 acad.exe 提升启动；非提升测试宿主 COM 激活即抛 0x800702E4
> （ERROR_ELEVATION_REQUIRED），未启动任何进程。acad.exe 内嵌 manifest 为 asInvoker，
> CLSID 无 Elevation 键——RUNASADMIN 兼容层是唯一提升源。
> 解除需用户决策（取消 acad.exe"以管理员身份运行"兼容设置，或授权提升运行自动化会话；
> 擅自移除可能破坏用户许可/破解环境，不在验证代理权限内）。
> 本次执行证据：outputs/autocad-verify-20261123/（3 真机测试显式跳过，矩阵不升级，
> Blocks.Add 签名序仍未核定）。

> **更正注记（2026-11-24 续轮，追加式，上文旧状态保留存档）**：RUNASADMIN 兼容层与
> 前代理 HKCU TypeLib 覆盖键均已由用户移除；COM 激活可用（非提升宿主直接激活成功）。
> 本轮真机 **3 绿/1 环境败**：GetInfo（Version=19.1s (LMS Tech)）/OpenSaveAs（R12→DWG
> 往返实体数保持）/CUIX 金丝雀绿；DrawingOps 败于 **TYPE_E_CANTLOADLIBRARY 0x80029C4A**
> （ModelSpace dispatch）。新核定环境根因：HKLM TypeLib {AB513495-C0DC-4E03-AD6E-E851E08428D1}
> 全部 lcid 路径指向 `Autodesk Sync\RealDwg\axdb19*.tlb`（该目录无 tlb 文件，仅 tbb.dll）；
> 真实 tlb 在 `Common Files\Autodesk Shared\`。前代理 HKCU 覆盖正是修此缺陷，移除后复现。
> **修复需用户授权**（重建 HKCU 覆盖或修正 HKLM 注册），本轮零触碰。
> DXF 夹具口径更正：Open 败因非版本标签——ACadSharp 3.8.35 DxfWriter 内容被 AutoCAD 2014
> 一律拒绝（AC1015 降级/手写最小 AC1015 均拒）；AcadLive 夹具改**手写最小 R12 DXF**
> （仅本地，共享 DxfFixture 默认不变）。适配器增 Run 层忙拒绝有界重试 + Dispose/Restart
> 忙拒绝上抛重试（Quit 残留修复）。Blocks.Add 探针被 TypeLib 缺陷阻断**仍未核定**
> （BlocksAddNameFirst=true 原值保持）。SaveAs 锚部分（COM 产出 ops-anchor.dwg + DwgReader
> 读回绿；COM 计数锚被阻）；人工目视 deferred。CUIX 哈希与备份逐字一致。
> 逐套件回归 1296 绿/1 环境败/0 跳过。**矩阵不升级**（AutoCAD 维持 CompatibleUnverified）。
> 解锁：用户授权 TypeLib 修复 → 重跑 DrawingOps + 步骤 4 探针 → 全绿后升级。
> 证据：outputs/autocad-verify-20261123/（f1-f23 + final-verify-report.md）。

> **更正注记（2026-11-24 收尾轮，追加式，上文旧状态保留存档）**：TypeLib 修复已由用户批准落地
> （HKCU 覆盖 {AB513495-C0DC-4E03-AD6E-E851E08428D1}\1.0\{0,804}\{win32,win64} →
> `Common Files\Autodesk Shared\axdb19chs.tlb`；HKLM 零触碰）。实测发现 controller 落地仅写
> 1.0 版本级默认值、缺 lcid/platform 叶键（g1 仍 0x80029C4A），按批准布局补全后 dispatch 全通（g2）。
> **AcadLive 4/4 真机绿（g4）**：GetInfo=19.1s (LMS Tech)/DrawingOps 全链（含 EnsureBlock+Insert+
> SaveAs DWG 读回 5 实体）/OpenSaveAs R12 往返/CUIX 金丝雀（哈希与备份逐字一致）。
> **步骤 4 探针核定：AutoCAD 2014 Blocks.Add 实测序=(origin, Name)，与 Autodesk 文档序相反，
> 与 ZWCAD 一致**——`BlocksAddNameFirst` 翻 false（g3 参数 0 转换失败实证→g4 绿）。
> 全 sln 回归 **1297 绿/0 败/0 跳过**（Acad 4 真机不再跳过）。**矩阵已升级 Verified**
> （verifiedAt 2026-11-24，versionRange "19.1"=实测 GetInfo 前缀；未实测版本 export gating 照旧警示）。
> 上文「3 绿/1 环境败」「探针未核定」「矩阵不升级」状态自此闭合。SaveAs 人工目视仍 deferred。
> 环境依赖：移除 HKCU 覆盖即复现 0x80029C4A（HKLM 坏值未修）；回滚指令见
> outputs/autocad-verify-20261123/c3-typelib-fix-record.txt。证据：g1-g7 + matrix-upgrade-report.md。

## 前置约束（CUIX 竞态根因 b，PR#17 事故教训）

1. 验证期间**禁止**并行运行任何 AutoCAD 自动化或人工会话——并发实例共享用户
   profile 会竞态损坏 acad.cuix，下次启动弹模态修复框挂起自动化。
2. 测试已串行化（xunit.runner.json + [Collection("AcadLive")]）；不得改回并行。
3. 验证前备份用户 profile CUIX（%APPDATA%\Autodesk\AutoCAD *\*\*\Support\acad.cuix），
   记录 SHA256；验证后复算比对（金丝雀测试自动做 zip CRC 校验）。

## 步骤

1. 确认安装：`AutoCAD.Application` ProgID 的 CLSID 必须有 LocalServer32
   （PowerShell：`Get-ChildItem 'Registry::HKEY_CLASSES_ROOT\CLSID\{...}'`）。
2. 运行条件真机测试：
   `dotnet test tests/CadAgent.Adapters.Acad.Tests --filter Category=RequiresAutoCAD`
   预期：4 测试全绿（不再跳过）。记录 AutoCAD 版本号（GetInfo 输出）。
3. 运行全量回归：`dotnet test CadAgent.sln`（含 ZWCAD 真机，若工作环境也有中望）。
4. **Blocks.Add 签名序探针核定**：DrawingOps_LiveVendorSession_ReadBack 的
   EnsureBlock 若 COM 报错（参数序不符），翻 `VendorProfiles.Acad.BlocksAddNameFirst`
   为 false 重跑；核定结果（文档序成立/相反）写入矩阵 testCoverage 与 spec §12。
   ZWCAD 前车之鉴：实测序=(origin, Name) 与 AutoCAD 文档序相反——不赌文档，真机核定。
5. SaveAs 格式确认：读回闸口已断言 DWG 可读；另用 AutoCAD 人工打开 ops.dwg
   确认无修复提示、实体完整（保真锚=厂商运行时，spec §3）。
6. CUIX 金丝雀：UserProfileCuix_ZipIntact 绿 + 备份哈希比对一致。
7. 证据归档：测试输出、版本号、探针核定结论、CUIX 哈希前后比对 →
   `outputs/autocad-verify-<date>/`（含 MANIFEST.txt）。

## 矩阵升级（须全部满足）

- 步骤 2-6 全绿且证据归档。
- `src/CadAgent.Cli/vendor-support.json` AutoCAD 条目：
  status → "Verified"，verifiedAt → 执行日期，versionRange → 实测版本，
  testCoverage → 实测覆盖描述（含探针核定结论）。
- spec §12 追加验证注记。
- 未实测版本仍保持 CompatibleUnverified（打开时警示，决策权归人）。

## 已知语义注记

- GetInfo 在守卫超时（已有 acad 进程）时报 Available=false → CLI 降级 DXF+警示。
  这是安全侧选择：忙≠不可用，但降级不丢数据；如需区分，后续切片细化 RuntimeInfo。
- accoreconsole（真无头）暴露面更小（无 CUIX 加载），本切片 deferred；
  COM 路径与 ZWCAD 同构，守卫机制已参数化可直接复用。

## 更正注记（2027-01-02，追加式）：矩阵新增 AutoCAD 21.0（2017）Verified 条目

- `src/CadAgent.Cli/vendor-support.json` 新增 `{"vendor":"AutoCAD","versionRange":"21.0","status":"Verified","verifiedAt":"2027-01-01"}`
  （19.1/2014 条目原样保留）。运行时 ProgID 已钉 `AutoCAD.Application.21`（`ExpectedLocalServerMarker="AutoCAD 2017"`）。
- 真机证据（2027-01-01，COM 宿主=AutoCAD 2017）：
  - G3-11 s1 门禁③：`Ok=True / LiveGate=Verified / TchWritten=2287/2287 / Dropped=0`；门禁③ `Verified=True / EntityCount=6628`，
    修复框探针 61/61、句柄抽样对账（`Document.HandleToObject`）64/64（`outputs/tch-writeback-acceptance/live-s1/report.md`）。
  - 授权门禁 `CADAGENT_LIVE_LANE=1`：`outputs/gate-p1-task10-live.log` = 6692 通过 / 0 失败 / 39 跳过
    （默认门禁 58 跳过 ⇒ live 19 条实际执行；其中 Acad 12 条未 skip，含 `AcadLiveTests.DrawingOps`：
    AddLine/AddText/AddCircle/EnsureBlock(Blocks.Add)/AddInsert→SaveAs→Close→DwgReader 读回、GetInfo、OpenSaveAs、CUIX 金丝雀）。
  - EXPLODE/SendCommand@2017：`outputs/gate-p1-t10-explode-2017d.log`
    （`ExplodePreprocessorLiveTests.ExplodeAll_OnT8Specimen…` 通过 1 / 失败 0 / 跳过 0）。前置（本机注册表，非 repo）：
    2017 两个默认 profile 的 `TRUSTEDPATHS` 含 `C:\Tangent\TArchT20V10\SYS21x64`（放行未签名 `tch_kernal.arx`，
    否则 EXPLODE 前弹「安全性 - 未签名的可执行文件」）；EXPLODE 期间白名单「绘图次序」警告框由
    `AcadRuntime.ExplodeAll` 的后台看门狗应答（`SetForegroundWindow` 后点击）。
- 未实测版本（含 2024-2026）不在此条目，export gating 照旧警示。

## 更正注记（2027-01-02，追加式）：B/C 真机验证（/p TArch20V10 + 安全弹框自动应答）

- B 真机（AutoCAD 2017，`CADAGENT_TARCH_VERSION=V10`、`CADAGENT_TARCH_DISCIPLINE=arch` → `/p TArch20V10`）：
  - `semantic scan --drawing <s3 副本> --native`：`nativeRead=2750 / nativeClassified=1655 / nativeReadFailed=0`，exit 0，前后 acad=0。
  - s1 标本首跑失败：`Item has already been added. Key in dictionary: 'LINEWEIGHT'`（栈：
    `Microsoft.CSharp.RuntimeBinder.ComInterop.IDispatchComObject.EnsureScanDefinedMethods` ←
    `AcadRuntime.ReadModelSpaceEntities` 的 `(string)entity.Handle` dynamic 访问）——该 TDb 实体 IDispatch 类型信息含
    重名成员，dynamic 绑定器全量成员扫描抛 ArgumentException。修复：读参路径实体成员统一按名 `InvokeMember`
    （`ReadComStringProperty` / HandleReader / ObjectNameReader / LayerReader / ParamReader / BboxReader），绕开 dynamic 绑定器；
    s1 修复后 `nativeRead=2177 / nativeClassified=1372 / nativeReadFailed=0`，exit 0，前后 acad=0。
- C 真机（安全弹框主机实测）：
  - 弹框形态：标题「安全性 - 未签名的可执行文件」，按钮「始终加载 / 加载一次 / 不加载」；正文（名称 tch_kernal.arx /
    位置 c:\tangent\TArchT20V10\sys21x64 / 发布者 / 日期）在 **DirectUIHWND** 内——`EnumChildWindows+GetWindowTextW`
    读不到 Static 文本；MSAA `AccessibleObjectFromWindow` 实测 childCount=1 读不到；**UI Automation** 可读
    （`UiaTextReader` 最小 COM 互操作：`CUIAutomation` ElementFromHandle/FindAll/CurrentName）。
  - 出现时机：非受信 profile 在 AutoCAD **启动阶段**（ARX 启动加载）即弹框，阻塞 COM 激活 / `/p` ROT 附着——
    早于 `Documents.Open`。看门狗覆盖三段：`EnsureApp` 激活/就绪等待（PID 未知按 acad 进程名匹配）、
    `EnsureAppTArch` 启动/附着/Gate1（按已启动 PID）、`Open`/`/p` 的 `Documents.Open`。
  - 证据（2027-01-02 11:12Z，默认 profile TRUSTEDPATHS 临时置 `;` 后还原）：`archinfo extract` s1 rc=0；
    采样器：安全弹框 11:12:42.948 出现 → 11:12:43.959 GONE（第二个 11:12:44.160 → 45.167 GONE），
    绘图次序警告 11:12:48.991 → 11:12:50.808 GONE；前后 acad=0；注册表逐字还原。
  - `/p TArch20V10` 去信任场景：启动期安全弹框 0.4s 被点掉（11:15:14.685 → 15.090），随后出现「图形修复」未知弹框
    （按钮仅「关闭」）不在白名单 → 看门狗不点、ROT 附着超时 105s 后 `--native` 降级为 0（fail-closed）。
  - 首次 C4 长跑（11:03）出现看门狗停扫：启动期看门狗曾在瞬时失败（置前台失败/文本未就绪）下累计 unknown 到
    上限后停止；已改为按原因去重、不停扫、单轮异常不杀线程。
  - 第四类白名单（2027-01-02，用户标注）：AutoCAD「图形修复」弹框（标题含「图形修复」，仅「关闭(&C)」按钮）——
    为上次异常/强制结束遗留的只读恢复列表（测试/自启实例不需要保存恢复态）→ 自动点「关闭」。
    真机复跑去信任 `/p TArch20V10`：此前被「图形修复」阻塞（11:15:16.699 出现、至 ROT 超时）本轮未再现该框；
    改为连续应答约 30 个「安全性」弹框后出现 1 个**无正文文本**的安全弹框（UIA 树仅按钮/SysLink，无 Text——`c7-diag.txt`），
    策略因路径不可判定不点击（fail-closed），105s ROT 超时后 `--native` 降级 0，acad 已清、注册表已还原。
