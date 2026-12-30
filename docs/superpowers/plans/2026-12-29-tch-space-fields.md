# TCH_SPACE 房间文本 / 孔布尔 / 填充面积解码（Batch 18）实施计划

> **Spec**: `docs/superpowers/specs/2026-12-29-tch-space-fields-design.md`

## Global Constraints

- 回复用中文；git 提交使用 Fake-msn 环境变量身份，不改 config。
- 标本/`outputs/` 不入库；不改 golden 数字；不伪造几何/文本；fail-closed。
- 合并前需 ISTQB 审查；push/合并逐次授权。
- 不改 `TchGeomService.DecodeFile`（保持 TCH_WALL-only）。

### Task 1: RE 核对
- [x] 反编译 TEntityBase::DwgInFields（d8=PScale、d10=LayoutRotation、TEntityFields）、TDbCurveEntity。
- [x] 反编译 DrawTextInExplode / GetNameDistRatio / GetNameDistRatioPlus / GetCodeDistRatio / GetAreaDistRatio / GetTextHeight / GetTextHeightArea / GetAreaByPrecision / IsDim* / GetText / GetSpaceDispFlag / GetSpaceDispMode / GetXml / GetTips。
- [x] 反编译 hatch getters（HasHatch/GetHatchStyle/Color/Scale/Angle/TrueColor/Layer）与 area getters（GetAreaLayer/Ratio/FloorThick/Stucco/ClearHeight/Type）。
- [x] 反编译孔布尔链 GetSubtractPolyByHoles / IsInBoundaryRange / PolysRelation / TchSubExport::Subtract（AcDbRegion/TGRegion2D）。
- [x] 标本 TEntityFields 探针：确认标本仅有 `填充真彩颜色=0xC0000000`；显示控制/方式、粉刷厚度字段样本无。

### Task 2: Core 解码扩展
- [x] `TchSpaceGeom` 扩展全字段 + `TchSpaceText` list + AreaText；保留旧属性兼容。
- [x] TEntityFields 捕获 map（嵌套/类型/208 占位）。
- [x] 文本生成：显示位、Name/Name2/Name3/Code/Area 比例与偏移、LayoutRotation 旋转、Scale、AreaText 格式。
- [x] Hatch/Stucco/TrueColor/FloorThick/ClearHeight/AreaRatio own9/legacy 0.7 areaTextHeight 解码。

### Task 3: Data / View 接线
- [x] `TchOverlayDecoder` 生成 room texts（`{handle}#T{i}`）与 `TchGeomRecord` hatch 元数据。
- [x] `TchGeomRecord` 可选 Hatch props；`TchOverlayStore` WallDto 加性字段 + 校验。
- [x] `TchRenderItems` HasHatch → RenderKind.Hatch（NaN 分隔、Fill）；普通仍 Polyline；Texts 已有渲染。

### Task 4: 测试
- [x] Core 新增 11 例（33 total）。
- [x] Data 标本断言更新（文本 20/256、面积、字段）；合成 overlay/store hatch 测试。
- [x] View hatch 渲染 Theory 测试。

### Task 5: 文档与门禁
- [x] 新建本批 spec 与本计划；父 spec 回填 Batch 18。
- [x] 删除临时探针；全量门禁绿（5153/0/47）后回填 closure；提交。
