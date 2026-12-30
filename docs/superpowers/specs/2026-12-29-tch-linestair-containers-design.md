# TCH_LINESTAIR 容器与剖切分支补齐 · Batch 23 设计 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §6）　**前置**：Batch 22（TCH_LINESTAIR，提交 `94f1981`，`docs/superpowers/specs/2026-12-29-tch-linestair-design.md`）

## 0. 目标与范围

**目标**：用真实新标本补齐 Batch 22 披露的四处残差：legacy ver8 扩展容器、ver9 mode=0x10 文本流容器、legacy tbf 非零指针计数、`TDbStair::ExplodeOrDraw2d` 的 2DFlag=2/4 分支，使 `tch-extra` 新标本中可读 `TCH_LINESTAIR` 全部解出，不引入新 fail-open。

**范围内**：
- `TchLineStairDecoder`：legacy 容器扩展至 ver 7/8（ver>7 尾部内联 GUID + ver>6 指针计数偏移），legacy tbf 指针计数非零放行（句柄流不参与 2D 几何）。
- 新增 ver9 容器：主数据 mode=0x10；文本流缺省的 `TDReadItem` 路径（固定 Y=0x41/xor=0x05，不删首/次字符）；无 GUID1、末尾明文 GUID；`TDbStair own=4/own18=0x10`、`TDbLineStair subOwn=3/sub18=0x10`；Origin 由主数据 3×BitDouble 直读世界 (X,Y,Z)。
- 新增 2DFlag=2 与 2DFlag=4：复用 `GetSectionPoly` 的 `param_3` 6 点与 A/B/s0/s1 构造闭合裁剪多边形（2：`[B,I10,Pminus,Pplus,I9,A,s0,s1]`；4：`[A,I9,Pplus,Pminus,I10,B,e1,e0]`），`PolyClip` 分类输出内部段(3)+边界段(5)（不输出外部段 0），随后输出 `param_3` 相邻 5 条折线；`GetSectionPoly` 失败时回落到原始侧边+踏步线。

**范围外 / 残余（fail-closed 或披露）**：
- `elec-notext.dwg` 8 条 `TCH_LINESTAIR` 文本流缺失（`TextBytes=null`），仍 fail-closed；未猜测容器语义。
- legacy own==4 / legacy subOwn==3 / stream subOwn<3、2DFlag 0/5..15、GetSideBeam 侧梁、ShowArrow 箭头、2DFlag=3 且 `SingleSectionControl=true`、XData `T20d1`、关联 `TDbHandRail` 裁剪、非 mm 单位无标本，仍 fail-closed/未重建。
- `param_3`/侧边曲线按直线特化（bulge 恒 0；TDbLineStair 侧边随 `GetSideCurve2d` 为直线）。

## 1. 新标本实测（`outputs/specimens/tch-extra/`）

| 标本 | 容器 | TCH_LINESTAIR | 解出 | overlay.LineStairs | 2DFlag 分布 | 说明 |
|---|---|---|---|---|---|---|
| arch-1p-0928 | ver=8 legacy-extended（own3/subOwn2） | 6 | 6 | 6 | 1×6 | 尾部内联 GUID、tbf 计数 5→0 指针、steps=7、StepWidth 270、StairWidth 1200 |
| arch-b17-18 | ver=5 legacy | 6 | 6 | 6 | 1×5、3×1 | 既有分支回归 |
| arch-b17-37 | ver=5 legacy | 6 | 6 | 6 | 1×5、2×1 | 2DFlag=2 真实样本 |
| arch-jt-19 | ver=5 legacy | 11 | 11 | 11 | 1×10、2×1 | 2DFlag=2 真实样本 |
| struct-2p-stair | ver=9 mode0x10 文本流（own4/subOwn3） | 36 | 36 | 36 | 1×11、2×5、3×15、4×5 | 2DFlag=4 真实样本；steps=11/16、StepWidth 260、StairWidth 1450/1650、rot 0/π/3π/2 |
| elec-notext | TextBytes=null（8 条） | 8 | 0 | 0 | — | 文本流缺失 fail-closed（8 个 handle 披露） |
| **合计** | — | **73** | **65** | **65** | — | 全部解出段有限坐标；标准 5 标本 Batch 22 的 53/53 口径不变 |

**样本**：
- `arch-b17-37` 2DFlag=2：steps=7、flags170=0x12、origin=(171329.827609, 59223.253567, 0)、rot=0、stepWidth=280、stairWidth=1450、13 段（5 内+3 边界+5 剖切线）。
- `arch-1p-0928` ver=8：steps=7、flags170=0x11、origin=(344308.291485, 291369.897515, 0)、stepWidth=270、stairWidth=1200、9 段（2 侧边+7 踏步）。
- `struct-2p-stair` ver=9（23B41）：steps=11、stepHeight=159.09、flags170=0x12、flags190=5、breakStart=0.3890080980144313、breakEnd=0.7109919019855687、origin=(1451323.314638, -79037.139853, 0)、rot=π、stepWidth=260、stairWidth=1650、15 段（2 侧边+11 踏步+裁剪/剖切线）。

## 2. RE 规格补充

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（只读）。

- **TEntityBase legacy 扩展（ver 7/8）**：`ver>7` 在 XDataMap 后追加内联字符串 GUID（`{...}`）；`ver>6` 的 tbf 指针计数存原始值，bit0 为 n+5、bit1 为 n+3（0 指针在标本存 5）。
- **TEntityBase ver=9**：`ver>=9` 且 `<10` 时为 mode=0x10；文本流不含 GUID1，字段顺序为 d8/d10/tbf/count → 实体字段/XData（文本流串）→ 明文 GUID；`TDReadItem` 走 mode<0x11 直连 filer 分支，文本串解密钥匙固定 Y=0x41、xor=0x05，不做首字符/第二位修剪。`TDbStair own=4` 与 `TDbLineStair subOwn=3` 的 `own18/sub18` 同为 0x10，9+4 个标量从文本流取；Origin 由主数据 filer vfunc 0x1a8 读 3×BitDouble，直接为世界 (X,Y,Z)（与 ver10 流序 (c,a,b) 不同）。
- **GetSectionPoly 参数**（`@0x1c4399a0`）：`A = side0 ⊕ len×breakStart`、`B = side1 ⊕ len×breakEnd`；`param_3 = [B, AB∩line(Pminus), Pminus, Pplus, AB∩line(Pplus), A]`（`line(P±)` 为过 P± 方向 `angleAB+75°` 的直线）。
- **ExplodeOrDraw2d branch2/4**：构造多边形后调用 `TchExport2::PolyClip`，输出列表顺序为 inside(3) 再 boundary/other(5)，外部段(0)不输出；随后输出 `param_3` 相邻点 5 条线（branch4 的 `param_3` 折线仍按正向输出）。branch2 多边形 `[B,I10,Pminus,Pplus,I9,A,s0,s1]`，branch4 多边形 `[A,I9,Pplus,Pminus,I10,B,e1,e0]`。

## 3. 实现设计

- **Core**：`TchLineStairDecoder.cs`
  - `Decode` 分派：`ver<=8 → DecodeLegacy`、`ver==9 → DecodeVer9`、`ver==10/11 → DecodeStream`。
  - `DecodeLegacy`：tbf 计数只消费不要求 0；`ver>7` 读内联 ASCII GUID 并要求 `{` 开头。
  - `DecodeVer9`：mode==0x10；`DecMode10` 固定钥匙解析文本流；9+4 标量、Origin 主数据直读 (X,Y,Z)、`TryInt` 与有限性校验同 stream。
  - `Build`：`twoDFlag ∈ {1,2,3,4}`；`BuildSection` 增 `P3`/`Polygon2`/`Polygon4`；`ClipClassify` 分类 inside/boundary；`Param3Lines` 输出 5 线。
- **Data/View/Sidecar**：无改动（overlay/store/render 消费同一 `Segments` 列表）。

## 4. 验收与测试

- **Core** `TchLineStairDecoderTests`（10 例，新增 5）：
  1. `Decode_LegacyV5_NonZeroTbfPointerCount_Ignored`：legacy tbf 计数 2 放行，12 段。
  2. `Decode_LegacyV8_Extended_InlineGuidAndCountOffsetIgnored`：ver8 扩展容器字段/坐标/9 段；截断 fail-closed。
  3. `Decode_StreamV9_Mode10_DirectOriginOrderAndMatchesLegacyGeometry`：mode0x10 字段、Origin 直序 (X,Y,Z)、与 legacy 逐段一致；无文本流/截断/非 0x10 mode fail-closed。
  4. `Decode_LegacyV5_2DFlag2_ClipsInsideAndBoundaryPlusFiveSectionLines`：13 段（5 内+3 边界+5 剖切线），首段内踏步坐标与 p3 首尾点断言。
  5. `Decode_LegacyV5_2DFlag4_ReversedSectionClipsInsideAndBoundaryPlusFiveLines`：13 段（反向保留上方内侧段，首段 y=1040），p3 正向 5 线断言。
  - fail-closed 用例补 2DFlag=5 非法边界、ver8 截断、ver9 无文本/截断/非法 mode。
- **真实标本实跑（`outputs/batch23-extra-stair-evidence.txt`）**：6 文件共 73 条 `TCH_LINESTAIR`，65/65 可读解出并进入 `overlay.LineStairs`，段坐标全部有限；`elec-notext` 8 条保持 fail-closed。
- **门禁**：见 §6 closure；标准 5 标本 53/53 口径不变（Batch 22 实测）。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchLineStairDecoder` | 新增 ver8/ver9 容器与 legacy tbf 非零计数支持；2DFlag 2/4 几何输出；2DFlag 0/5..15 仍返回 null |
| `TchLineStairGeom` | 无结构变化；`Version` 增 8/9 真实值，`TwoDFlag` 增 2/4 |
| Data/View/Store | 无变化（消费同一 `Segments`） |
| 标本/测试夹具 | 新标本仅存 `outputs/specimens/tch-extra/`（不入库）；Core 单测用合成负载覆盖新分支 |

## 6. Closure（2026-12-29 实测）

- **交付**：新增 ver8/ver9 容器、legacy tbf 非零计数放行、2DFlag=2/4 裁剪与剖切线；Core 新增 5 例单元测试（共 10 例全过）。
- **真实标本**：`tch-extra` 6 文件 73 条 → 65/65 可读解出（arch-1p-0928 6/6 ver8、arch-b17-18 6/6、arch-b17-37 6/6 含 2DFlag2、arch-jt-19 11/11 含 2DFlag2、struct-2p-stair 36/36 ver9 含 2DFlag 1/2/3/4），overlay 与解码数一致，全部段坐标有限；`elec-notext` 8 条 TextBytes=null 保持 fail-closed。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5228 通过 / 0 失败 / 47 跳过**（11 项目全绿；相比 Batch 22 的 5223 新增 5 例即 Core 解码测试；临时探针已删）。
