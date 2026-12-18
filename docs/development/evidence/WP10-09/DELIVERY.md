# WP10-09 移动作业接入说明

本次在原服务注册上增设 `S1-WMS-MOBILE-3`。首次接入先读 `GET /api/v2/wms/tasks/capabilities` 的 `workContract`。旧 `writesAvailable` 仍只描述平铺 V2。新合同的 `quantityDispatchAvailable` 为 false。

## 写者与查询

| 写者或读者 | 授权与范围 | 本次效果 |
|---|---|---|
| MobileController、MobileTasksV1Controller | 各自的当前动作、历史任务与两端实际库位 | 保持原样 |
| MobileTasksV2Controller 原平铺命令，含旧 MOVE、源同步和 Slotting 内部调用 | 原 Owner 边界 | PostgreSQL 继续拒绝未采用的旧写入，旧合同、事件和历史分析不变 |
| LabelJobsController 和既有网关 | 原 `label-print`、`label-manage` 与设备门 | 继续写原生作业及打印回执，新增作业只读取冻结快照及原领取记录 |
| 新 `work-tasks` | 始终要求 `wms-mobile:view`、字段与两端库位。按动作追加权限。标签另需 `label-print`，副本另过 FILE、工程版及父产品读门 | 在 OperationsOwnerV1 同一 PostgreSQL 事务内追加任务版本、原命令、回执和审计 |
| 原键和副本读者 | 原操作限原主体按当前读权读取。副本按任务与 FILE 当前读权复核。无权、缺失和跨租户同为 404 | 历史回执保留当时决定，当前副本读另给封止操作或不可用状态 |

下列路径相对 `/api/v2/wms/tasks/work-tasks`。所有写请求均为封闭 JSON 对象。客户端发送前保存意图及操作键。

- 集合 POST 传入 `contract`、`operationId`、`action=create` 和 `source`。现场指令的来源行为独立 UUID，范围版固定为 `1`，与租户、动作共同确定业务根。MOVE 使用仓库、两个库位、品目、十进制数量字符串及单位。LABEL 使用原标签创建操作键、用途和工作库位，不提供库存数量。任务用 UUID 寻址，不产生正式业务单号。
- 集合 GET 默认本人和未派的开放任务，每页 50。用 `openOnly=false` 查看当前范围内全部，`page` 从 1 开始。单个任务和扫码要求分别用 `GET /{taskId}` 和 `GET /{taskId}/scan-profile`。
- 单个任务 POST 至 `/{taskId}`，携带 `contract`、`operationId`、`action`、`taskId` 及上次读取的 `expectedTag`、`executionId`、`executionVersion`。未领取的执行 ID 是全零 UUID。分派用 `assign` 和 `assignedTo`，停工、交班、接管、取消分别用 `pause`、`release`、`takeover`、`cancel` 加 `reason`。只有新领取、接管或暂停后重新启动会创建新代次，旧代扫码仍留原件。
- `claim`、`start`、`release`、`takeover`、`scan`、`complete` 及声明设备的暂停须使用当前原生会话。服务复核原签发证据、当前登记版本、状态和仓库库区。`deviceId` 只作匹配。用登记私钥对 UTF-8 的合同名、租户 UUID、主体 UUID 和原始 JSON 对象逐段用 LF 连接后的字节签名，UUID 用小写 D 格式。请求头 `X-Mobile-Signature` 为 RSA PKCS#1 SHA-256 或 ECDSA SHA-256 的 Base64 签名。
- MOVE 的 `scan` 对象含 `clientScanNo`、`profileDigest`、`step`、`raw`、`inputKind`。依次按 FROM、PRODUCT、TO 原值扫描，QUANTITY 显式手填。当前解析版只接受精确原值，拒绝超长、复合码部分匹配或隐式换算。`completion` 必须带同一执行完整有序的 `acceptedScanRefs`、`profileDigest`、`quantity`。标签无数量，步骤集合为空。
- `adopt-copy`、`replace-copy`、`seal-copy` 使用分派权。传入 `copy.copyId` 及 FILE 返回的完整 `copy.content`。替换还传原副本 ID `copy.replaces`。旧副本封止和新副本采用共一个决定。封止命令传当前副本 ID 和原内容引用。用 `GET /{taskId}/copies/{copyId}` 读当前资格。只改变任务资料，不构成纸本去向、库存或质量放行证据。
- `GET /operations/{operationId}` 返回当时的原回执；`GET /operations/{operationId}/outcome` 返回完成意图的原 Owner 键、输入摘要、执行、业务根和已知结果。缺原生适配时 `REQUIRED_FENCED`、零派发。已有打印受理时只能查原键，迟到的网关回执可改变查询观察，原回执字节保留。V2 没有写前设备 submissionKey 及物理确认原件，不能补造或自动重印。

## Web 恢复和回执比较

每次 POST 前（包括重试）同步保存 `identityStamp`、原键、完整正文和其中的强标签，状态为 `UNKNOWN`。同身份重挂时只查该键。传输中断、503 提交未知、409 `WORK_OPERATION_CONFLICT`（同键异体）、未识别的冲突或查询 404 都不能证明已回滚。查询返回的拒绝也不能开放重试。卸载、请求序号和身份检查阻止旧响应覆盖当前状态。

采用和替换的 POST 收到 409 `FILE_CONTENT_NOT_AVAILABLE` 时，新文件的使用资格检查已拒绝，事务已回滚，原副本未封止。保存拒绝原因和原意图，重挂仍显示原因，限制解除后可按原键同体重试，也可明确放弃。409 `WORK_PAUSED`、`LOCATION_OPERATION_BLOCKED` 和 503 `TECHNICAL_RETRY` 沿用已有回滚重试规则。提交或回滚不确定时服务返回 503 `OPERATIONS_OUTCOME_UNKNOWN`，不得据此重投。

组件的 `clearDraft` 统一清理键、待恢复正文、分派或暂停输入、作业草稿和副本表单。入口为匹配原回执、放弃已回滚草稿、确认未写入的参数或版本拒绝、打印管理命令被拒、身份切换或重挂时身份不符。打开、关闭副本表单和切页只重置尚未发送的输入，不能替换待恢复意图。放弃后重新提交使用新键。

下表对应 `mobileWork.ts` 的 `matchesWorkReceipt` 和 `matchesFile`。比较失败时不显示为成功，不清除原键。

| 比较对象 | 必需字段与匹配规则 | 缺字段处理 |
|---|---|---|
| 通用 | `operationId` 按非零 UUID 值比较，`action` 一致。结果任务的 `tag` 必须符合 MW3 格式且绑定结果任务 `id` | 两侧均要求自有非空字段，任务对象缺失、UUID 非法或标签残缺均拒绝 |
| 创建 | `sourceLine` 按非零 UUID 值比较。`kind/scopeVersion/warehouseCd/from/to` 逐项相同，MOVE 还比 `product/quantity/uom`，LABEL 还比 `labelOperationId/purpose`。结果须为 `RECORDED` | 任一侧无来源对象、缺对应种类的必需字段或值为空均拒绝 |
| 已有任务 | `taskId` 匹配任务 `id`，`expectedTag` 原串相同且绑定该任务。`executionId` 按 D 形 UUID 值比较，仅此字段允许未领取的全零哨兵。`executionVersion` 为相同的安全整数 | 单侧或两侧同缺、空值、非法 UUID、非有限数均拒绝，版本 0 有效 |
| 分派、暂停、取消 | 结果为 `RECORDED`。分派比 `assignedTo`，暂停和取消分别要求 `PAUSED` 和 `CANCELLED` | 分派双方均需自有非空值，结果缺决定或所需状态即拒绝 |
| 副本 | `copy.taskId` 匹配请求目标，`copyId` 和替换时的 `replaces` 按非零 UUID 值比较。采用、替换要求 `ACTIVE` 和对应 `COPY_ADOPTED/COPY_REPLACED`，封止要求 `SEALED` 和 `COPY_SEALED` | 缺副本、必需标识、决定或状态即拒绝，替换双方同缺原副本也拒绝 |
| FILE 引用 | 双方 `id` 按非零 UUID 值比较，`owner` 固定为 `Main.File.Content.v1`，`version` 为 `1`，`hashAlgorithm` 为 `SHA256`，`digest` 为 64 位小写十六进制，逐项比对摘要、`byteLength` 和 `mediaType` | 逐项检查自有字段。任一侧缺失、null、空串、非正安全整数长度或双方同错 Owner 均拒绝 |

## 仍待采用

| 下游卡 | 后续验收 |
|---|---|
| WP05-17 | 固定发放成员和接收者，分别核实原副本采用、当前资格、旧纸本去向 |
| WP10-10 | 调拨准入和受控现场指令的真实来源范围、预约、容量与份额 |
| WP10-12 | 各 kind 的准确 Owner 适配、数量和盘点、部分完成余量、原结果和最终资格 |
| WP10-25 | 变更前后范围、阻新效果和未决清空 |
| WP10-42 | 真实设备派发及原查询、设备原件与源应用分离 |
| WP13-05 | 门户可披露范围、分页缓存、每次导出重核 |
| WP13-14 | 运营事实完整 cut、任务与设备的实际口径 |
| WP14-04 | 采购来料、检验及入库原键闭环 |
| WP14-05 | 制造领料与完工入库实证 |
| WP14-06 | 财务、退货和关账闭环 |
| WP14-07 | 工程、OA、SPACE 采用闭环 |
| WP14-08 | 跨域撤权、未知和迟到恢复专项 |
| WP14-09 | 隔离库前向迁移、旧写者兼容和切换回退演练 |

R1 未给本模块另立修订合同。原始 32 项按执行回执逐条记录。别名整批导入、无损换算、完整原生离线程序、物理打印和分析专项未在本次基础合同核销，需总控核实直接责任卡。
