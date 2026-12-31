# TCH_RECTSTAIR / TCH_LINESTAIR 侧梁（`TDbStair::GetSideBeam`）补齐设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §5）　**前置**：`2026-12-31-tch-rectstair-outrail-design.md`（`c72ee3a`，Task 8 前序）

## 0. 范围

**目标**：点亮 `TCH_RECTSTAIR` flags bit20/bit21 与 `TCH_LINESTAIR` flags170 高半字节 bit1/bit2（`GetSideBeam(0/1)`），按
`TDbStair::ExplodeOrDraw2d @0x1c434e20` 341–521 行直线分支重建侧梁折线并并入既有 `Segments` 曲线表（不新增字段/overlay 路径）。

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`），Ghidra 12.1.4 / REA 只读。

## 1. RE 事实（本次新增）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbStair::GetSideBeam` | `0x1c43a550` | `Get3DFlag(this) & (side==0 ? 2 : 4)`；`Get3DFlag = flags170 >> 4` |
| `TDbStair::SetSideBeam` | `0x1c43d580` | `flags170 = (3DFlag \|/&~ mask)<<4 \| 2DFlag`；side0→3DFlag bit1(2)、side1→bit2(4)；写 `this+0x170` |
| `TDbStair::ExplodeOrDraw2d` | `0x1c434e20` | 214–215 虚函数 `+0x598` = `GetSideCurve2d(0/1)`；217–232 按 `flags190 & 0x800/0x1000` 追加原始侧曲线；309–314 两侧 bulge 均 ~0 → `iVar28=0`（跳过交点裁剪）；341–521 侧梁分支；536–633 踏步线；`0x1c435ee4` 起还原原始侧曲线后再进 2DFlag 分支 |
| `TGGeDirectionCurve::Offset` | `0x1c48cdc0` | 直线分支（`\|bulge\|<=1e-6`）：`angle=acutAngle(p1,p2)`，两端点各沿 `angle−π/2` 平移 `dist`（`acutPolar`），返回 bulge=0 新曲线 |
| `TGGeDirectionCurve::Polar` | `0x1c48dc10` | 取曲线上距起点 `dist`（flag=1 按距离）点；直线=起点+单位方向×dist |
| `TGGeCurveSegment::GetLength` | `0x1c48b840` | 直线=两端点欧氏距离（平移保持等长） |
| `TDbRectStair::ExplodeTo` | `0x1c416d30` | 197–211 行映射 flags：`>>20&1`（bit20/0x100000）→ 子跑 side=`startSide`；`>>21&1`（bit21/0x200000）→ side=`1−startSide`；两跑相同，经 `SetSideBeam` 写入子跑 flags170 |
| `TDbStair::SetBeamThick` | `0x1c44abe0` | 写 `this+0x1a0`（d1a0）；`ExplodeTo` 尾部 `0x1c4193b7` 起 `GetBeamThick(rect) @0x1c4495e0 = rect+0x1d0` → `SetBeamThick(child)` ⇒ 子跑 `d1a0 = rectD1d0` |
| `TDbStair::SetBeamHeight` | `0x1c40d7a0` | 写 `this+0x198`（d198）；`GetBeamHeight(rect) @0x1c185390 = rect+0x1c8`（2D 未消费） |

### 1.1 直线侧梁几何（`ExplodeOrDraw2d` 341–521 直线分支）

- 侧曲线：`s0=(ox,oy)`、`s1=Polar(s0,rotation,stairWidth)`、`e0=Polar(s0,rotation+π/2,length)`、`e1=Polar(s1,rotation+π/2,length)`（既有 `GetSideCurve2d` 模型）。
- `GetSideBeam(0)!=0`：`Offset(side0, dist=+d1a0)`（asm `0x1c4353aa`：`XMM2=[r12+0x188]=obj+0x1a0`）→ `side0'`；追加 3 条曲线：
  `orig P1→P1'`、`orig P2→P2'`、`P1'→P2'`（`0x1c435576`–`0x1c435695`），随后侧曲线替换为 `side0'`。
- `GetSideBeam(1)!=0`：`Offset(side1, dist=-d1a0)`（asm `0x1c4356b7`：`d1a0 XOR [0x1c6ef440](0x8000000000000000)`）→ `side1'`；同样追加 3 条曲线（`0x1c43587d`–`0x1c435999`）。
- 追加顺序整体为：`[原始 side0（未隐藏）] [原始 side1（未隐藏）] [XData T20d1>0.1 曲线，未重建] [side0 侧梁 3 条] [side1 侧梁 3 条] [踏步线]`。
- 直线侧曲线 `angle(p1→p2)=rotation+π/2` ⇒ 平移方向 `rotation`：`side0'` 沿 `+rotation·d1a0`、`side1'` 沿 `−rotation·d1a0`。
- 踏步线（`0x1c435c5b`–`0x1c435d6c`）：`k=0..intervals`，`Polar(侧曲线, k×length/intervals, 1)` 连接两侧；侧曲线已替换为偏移曲线 ⇒ 踏步线端点落在偏移侧曲线上（未置位侧保持原侧）。隐藏侧位（`flags190` bit11/12）只抑制原始侧曲线追加，不抑制侧梁/踏步。
- `iVar28!=0` 交点裁剪分支（`0x1c4353c7`–`0x1c435575`）仅在曲线侧梁（`TDbCurveStair` 非直线）进入；`TDbLineStair` 两侧 bulge=0 → `iVar28=0`，不经过。
- 2DFlag 2/3/4 裁剪多边形由**还原后的原始侧曲线**构造（`0x1c435ee4` 起还原），侧梁/偏移侧/踏步曲线仅作为曲线表成员被同一多边形裁剪。

## 2. 实现

- **Core `TchLineStairDecoder.Build`**：移除 `(threeDFlag & 6) != 0` 拒绝；新增 `OffsetStraight`（镜像 `TGGeDirectionCurve::Offset` 直线分支）；两侧按 `GetSideBeam` 偏移并追加连线/偏移侧曲线；踏步线改用 `eff0/eff1` 起点沿 `rotation+π/2` 等分；`d198/d1a0/d1a8` 增加有限性守卫。`DecodeLegacy` 在 `stairOwn<=2` 且带侧梁位时 fail-closed（+0x1a0 未随载荷读入，ctor 默认值未取证）。
- **Core `TchRectStairDecoder`**：`allowedFlags` `0x47260Fu → 0x77260Fu`（增 bit20/21）；`Build` 增 `rectD1c8/rectD1d0`（两容器解码路径传入）；子跑 flags170 高半字节 = `(kind!=2 ? 1 : 0) | sideBeamBits`（`runSide0Beam`/`runSide1Beam` 按 §1 映射），子跑 `d1a0=rectD1d0`、`d198=rectD1c8`、`d1a8` 保持 120（ExplodeTo 未赋值，2D 未消费）。
- **Overlay/View**：侧梁与主几何同属 `TDbStair::ExplodeOrDraw2d` 曲线表，直接进入 `TchLineStairGeom.Segments` / `TchRectStairGeom.Segments` → 既有 `overlay.LineStairs` / `overlay.RectStairs` / 侧车 / 会话矩阵 / View，无新增字段与计数变化（矩阵保持 37）。

## 3. fail-closed 与披露

- **仍 fail-closed**：
  - `TCH_LINESTAIR`：legacy `stairOwn<=2` 且侧梁位（+0x1a0 未读入）；2DFlag 非 1–4（含带侧梁位）；ShowArrow；`flags190` 未知位（含带侧梁位）；既有截断/非法字段/`SingleSectionControl` 等。
  - `TCH_RECTSTAIR`：`allowedFlags` 之外任意位（含 bit4、bit19 等，即使同时置位侧梁位）；既有非法字段/容器组合。
- **披露（未重建）**：
  - `TDbCurveStair` 弧侧梁交点裁剪分支（`iVar28!=0`，SetPoints/Intersection）；本解码器只处理 `TDbLineStair` 直线侧曲线，不可达，未建模。
  - XData `T20d1 > 0.1` 附加曲线（既有披露；与侧梁组合未建模）。
  - `d1a8`（子跑 +0x1a8）在 `ExplodeTo` 未赋值且 2D 未消费，保持既有占位 120。
- **标本覆盖诚实说明**：17 条 `TCH_RECTSTAIR` 标本 flags 全为 `0x60605`（bit20/21 均 0）；`TCH_LINESTAIR` 全部有样标本 flags170 ∈ {1,17,19}（3DFlag 仅 0/1）。**无任何标本触发侧梁分支**；本任务覆盖为合成用例 + RE 反汇编事实，标本测试未改动且保持 17/17、53/53（含 tch-extra 65/65）。

## 4. 验收

- Core `TchLineStairDecoderTests`：侧梁 0/1/双侧三段坐标与段数（15/15/18）、旋转 π 偏移方向、stream 与 legacy 一致、2DFlag 2/3 + 侧梁裁剪冒烟；负向：`flags170=0x68`（2DFlag=8 含侧梁位）、`stairOwn=2` + 侧梁位、侧梁 + 未知 `flags190` 位。
- Core `TchRectStairDecoderTests`：bit20/bit21/双侧 + kind2 段数（30/30/36）与子跑侧梁坐标；startSide=1 映射翻转；kind0 剖切 + 侧梁；负向：bit4、bit19、侧梁+bit4 仍拒绝。
- Data `TchOverlayDecoderTests`：`LineStairV5(flags170:0x21)` 15 条折线进入 `LineStairs`（侧梁连线/偏移侧/踏步坐标）。
- 标本测试未改：17/17、65/65、零分母不回归。

## 5. Closure（2026-12-31 实测）

- 交付：`TchLineStairDecoder.Build` 侧梁几何 + `OffsetStraight`；`TchRectStairDecoder` bit20/21 映射 + 子跑 d1a0/侧梁位透传；Core 新增 5 例（LineStair 4、RectStair 1）+ Data overlay 1 例，原侧梁负向断言替换为其它仍 fail-closed 用例并新增带侧梁位的隔离负向。
- 子集测试：Core `TchRectStairDecoderTests|TchLineStairDecoderTests` 31/31；Data `TchOverlayDecoderTests|TchLineStairSpecimenTests|TchRectStairSpecimenTests` 54/54。
- 全量门禁：`dotnet test CadAgent.sln -v minimal` **6007 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1861、Data 1928/6 skip、View 936/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 7 的 6001 新增 6 例：Core 5 + Data 1）。`git diff --check` 干净；改动 `.cs/.md` 均 LF；标本/`outputs/` 未入库。
