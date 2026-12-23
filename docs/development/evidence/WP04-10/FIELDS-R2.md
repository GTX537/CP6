# WP04-10 第 2 轮页面字段核对

前六列保留 WP04-10-VERIFY-R1 的 FIELDS.md 原始核查记录，行号、页面声明及缺口均指第 1 轮。末列为本轮处理。数组的每个元素适用同一规则。

本轮入口为 formalQuoteContract.ts、formalQuoteChecks.ts 和 formalQuote.ts。原件不一致或必需字段缺失时，读结果不采用，写结果保留未决。合同允许的可空项缺省与 null 等价。

| 返回对象与来源 | 字段 | 服务端类型 | 页面声明 | 与本单或原请求比对 | 缺失或矛盾时 | 本轮怎样处理 |
|---|---|---|---|---|---|---|
| 外层（控制器 20–112） | code | int / string | 错误按字符串 | 错误码与 HTTP 状态组合，成功由 HTTP 层处理 | 未知写结果保留原键，404 按状态清屏 | 成功由 HTTP 层解包，拒绝按状态与显式错误码处理。未知 409、503 只查回。 |
| 外层 | data | 按入口 | 是 | 按接口解包后分流 | 缺失进入失败或未决 | 按入口验整份 data。读取失败清屏，写入和查回失败留键。 |
| 外层 | message | string? | 否 | 不信任返回正文，按本地错误码提示 | 采用通用提示 | 不比较。服务端文案不作为依据，按本地错误码翻译。 |
| 回执（控制器 96–103） | operationId | Guid | 是 | 写及查回对原键，读只验非零 UUID | 拒收 | 写和查回对操作 UUID，首次读验 UUID，应用还对 applicationId。 |
| 回执 | action | string | 是 | 动作与阶段枚举，写还须对应命令 | 组合非法拒收，阶段附属证据未全核 | 对命令动作与阶段矩阵，普通读也核合法组合。 |
| 回执 | intentDigest | string | 是 | 只验 64 位小写十六进制，不重算 | 格式错拒收，异值可过 | 服务端新签发，无独立原件。核 64 位小写十六进制，另对完整命令。 |
| 回执 | eTag | string | 是 | 验根、修订与摘要形状，不重算内容 | 格式错拒收，合法外形下正文可异 | 发出前强标签与原命令逐字对。新标签验根、下一修订和摘要形状，不重算服务端摘要。 |
| 回执 | outcome | string | 是 | 写须 COMMITTED 或封存 NO_CHANGE，普通读未核 | 写拒收，读未拦 | COMMITTED 或封存 NO_CHANGE。新发结果无独立状态原件，两者均须对原稿。 |
| 回执 | evidenceMode | string | 是 | DEMO 或 REAL，历史与当前头一致 | 无效拒收，写回未对已载入模式 | 原稿模式不变，新建和首次读取验 DEMO / REAL。 |
| 回执 | quoteId | Guid | 是 | 当前根或原命令 UUID，175–196 | 拒收 | 按 UUID 对当前根或命令。复制结果用新根，源根另对原稿。 |
| 回执 | revision | long | 是 | 正安全整数，新建或复制为 1，其余按原标签加 1 | 缺失或错序拒收，当前读无原修订可对 | 新建和复制为 1，其他由原强标签加一，读取与新标签同修订。 |
| 回执 | versionNo | long | 是 | 安全非负整数，首稿 0，封存正数，历史等于所选版 | 未核封存递增或后继保留原版号 | 首稿为 0，封存为原稿下一版，其余不变。历史对指定版。 |
| 回执 | phase | string | 是 | 动作与阶段枚举，写还须对应命令 | 组合非法拒收，阶段附属证据未全核 | 查动作与阶段矩阵和发出前阶段，审批标识随阶段核实。 |
| 回执 | body | QuoteBodyV1 | 是 | 验正文，CREATE 和 SAVE 还对原正文 | 缺失拒收，其他动作未对当前已保存稿 | 新建保存对命令，复制只允许合同规定的重映射和清空，其他整份对原稿。 |
| 回执 | legacy | QuotationDto? | 是 | 新建核旧单号，其他路径只比较差异 | 直接新建可空，其他内容或关系不核 | 首次旧档对旧单号、据点、业务员及附表关系。后续与原稿全比。 |
| 回执 | sources | QuoteSourcesV1? | 是 | 若有则验，SEALED 必须有 | 其余可空，未核审批阶段缺源或草稿多金额 | 保存对选择原件，后继清空，评审到封存与原稿全比。无第二份时核正文和内部关系。 |
| 回执 | copiedFrom | Guid? | 是 | 复制对源根和正版本号 | 复制缺失拒收，未校复制后的正文 | 成对校验。复制与源稿和命令一致，其后不变。 |
| 回执 | copiedVersion | long? | 是 | 复制对源根和正版本号 | 复制缺失拒收，未校复制后的正文 | 成对校验。复制与源稿和命令一致，其后不变。 |
| 回执 | legacyFields | QuoteLegacyFieldsV1? | unknown | 未与旧单或行号对照，只进入版本差异 | 允许空，矛盾未拦 | 旧档单号、明细号、计算号逐项关联，后续整份对原稿。 |
| 回执 | submissionId | Guid? | 是 | 送审验非零，接收和应用对请求 | 其他阶段可缺，读 REVIEW 缺值仍可操作 | 送审新发非零 UUID，其后对原稿。接收和应用也对命令。 |
| 回执 | decisionId | Guid? | 是 | 接收和应用对请求 | 其他阶段可缺，读 DECIDED 缺值仍可操作 | 接收起必有，接收、应用对命令，应用和封存对原稿。 |
| 回执 | decision | string? | 是 | 接收验枚举，应用还对阶段 | 普通读及封存未核决定与阶段 | 接收首次出现验枚举，应用对决定及阶段，封存只认原批准。 |
| 回执 | applicationId | Guid? | 是 | 应用须等于操作键 | 封存或普通读缺失未拦 | 应用时对操作键，封存时对原批准稿，其他阶段须空。 |
| 回执 | request | QuoteCommandV1? | 是 | 写及查回必须有原命令且递归相等，普通读正常为 null | 写缺失转未决，普通读不核 | 普通读取为空。回执和查回对完整冻结命令，双方先验必需项。 |
| 回执 | totals | QuoteTotalsV1? | 是 | 若有则验，SEALED 必须有 | 其余可空，未核审批阶段缺源或草稿多金额 | 仅封存有金额。逐行与整单定点核算，不反推税率或舍入。 |
| 回执 | versionDigest | string? | 是 | 封存校摘要格式 | 非封存可空，未对内容重算 | 仅封存有值。新签发无原件，验摘要形状。 |
| 回执 | disclosures | QuoteEstimateDisclosureV1[]? | 是 | 未核行、估算版本、摘要及条件归属 | 未封存允许空，封存缺失不拦，错误值可展示 | 封存按有估算的稳定行一一核对。没有估算必须为空数组。 |
| 回执 | conditions | EngineeringQuoteConditionV1[]? | 是 | 未核行、估算版本、摘要及条件归属 | 未封存允许空，封存缺失不拦，错误值可展示 | 仅封存可有工程条件。无第二份工程原件，验各项合同。 |
| QuoteSummaryV1（FormalQuoteContractV1.cs:135） | quoteId | Guid | 是 | 同根 UUID，357–374 | 拒收 | 与请求根按 UUID 比较。 |
| QuoteSummaryV1 | revision | long | 是 | 修订正，版号非负，安全整数 | 拒收 | 同一修订对已读头的版号、标题、阶段和模式。新修订无第二份原件，核类型、枚举及范围。 |
| QuoteSummaryV1 | versionNo | long | 是 | 修订正，版号非负，安全整数 | 拒收 | 同一修订对已读头的版号、标题、阶段和模式。新修订无第二份原件，核类型、枚举及范围。 |
| QuoteSummaryV1 | title | string | 是 | 仅非空 | 缺失拒收，未知阶段显示待核对 | 同一修订对已读头的版号、标题、阶段和模式。新修订无第二份原件，核类型、枚举及范围。 |
| QuoteSummaryV1 | phase | string | 是 | 仅非空 | 缺失拒收，未知阶段显示待核对 | 同一修订对已读头的版号、标题、阶段和模式。新修订无第二份原件，核类型、枚举及范围。 |
| QuoteSummaryV1 | evidenceMode | string | 是 | DEMO 或 REAL | 拒收 | 同一修订对已读头的版号、标题、阶段和模式。新修订无第二份原件，核类型、枚举及范围。 |
| QuoteSummaryV1 | currency | string? | 是 | 无裁剪时直接展示含税与币种，未作金额联算 | 草稿或裁剪可空，冲突未拦 | 同修订对已读头的币种，未裁剪且有金额必须有币种。 |
| QuoteSummaryV1 | net | string? | 是 | 无裁剪时直接展示含税与币种，未作金额联算 | 草稿或裁剪可空，冲突未拦 | 同修订对已读头的可见金额。可见封存金额三项同核，定点净额加税额等于含税额。其他阶段可全空。裁剪时不显示或合计。 |
| QuoteSummaryV1 | tax | string? | 是 | 无裁剪时直接展示含税与币种，未作金额联算 | 草稿或裁剪可空，冲突未拦 | 同修订对已读头的可见金额。可见封存金额三项同核，定点净额加税额等于含税额。其他阶段可全空。裁剪时不显示或合计。 |
| QuoteSummaryV1 | gross | string? | 是 | 无裁剪时直接展示含税与币种，未作金额联算 | 草稿或裁剪可空，冲突未拦 | 同修订对已读头的可见金额。可见封存金额三项同核，定点净额加税额等于含税额。其他阶段可全空。裁剪时不显示或合计。 |
| QuoteSummaryV1 | redactedFields | string[] | 是 | 自有数组，非空隐藏金额 | 缺失拒收，未核元素内容 | 按裁剪字段枚举校验，任一裁剪隐藏全部金额。 |
| 候选（控制器 42） | quoteId | Guid | 是 | 按 UUID 对当前根，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 候选 | eTag | string | 是 | 与当前头完整标签相等，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 候选 | request | QuoteBodyV1 | 是 | 两侧验正文并递归对当前草稿，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 候选 | items | QuoteCandidateV1[] | 是 | 须为数组，每项均过 148–160 | 缺失或坏项整组拒绝，空数组合法 | 验数组与条数上限，任一候选矛盾整批不采用。 |
| QuoteCandidateV1（FormalQuoteContractV1.cs:70） | label | string | 是 | 只验非空，未校内容和候选对应关系 | 空拒收，错文案仍显示 | 服务端生成，无原件，验非空。 |
| QuoteCandidateV1 | body | QuoteBodyV1 | 是 | 核固定字段和行意图，客户、商品和选价可变 | 固定字段冲突拒绝，选择字段待服务端核实 | 除客户、币种、产品、类型、单位、价格与依据、估算外，整份对原稿。可变字段按正文合同验。 |
| 选择（控制器 56–57） | quoteId | Guid | 是 | 按 UUID 对当前根，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 选择 | eTag | string | 是 | 与当前头完整标签相等，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 选择 | request | QuoteBodyV1 | 是 | 两侧验正文并递归对当前草稿，143 | 拒收 | 对当前根、原强标签及完整草稿，双方先验必需项。 |
| 选择 | context | string | 是 | 验非空，未解析，保存交由服务端核票 | 空拒收，非空错票留到服务端 | 每次签发，无可解读原件。核非空，保存命令及回执原样比，服务端验票。 |
| 选择 | sources | QuoteSourcesV1 | 是 | 对应主体、来源、汇总各行，162–173 | 拒收 | 对正文和工程主体的共同字段及行关系。保存再对本次完整选择来源。 |
| 选择 | expiresAt | DateTimeOffset | 是 | 可解析且晚于页面当前时间 | 缺失或过期拒收 | 每次签发，无独立原件，核时刻格式和未到期。 |
| 选择 | subject | EngineeringQuoteSubjectV1 | 是 | 对应主体、来源、汇总各行，162–173 | 拒收 | 对工程行、草稿、根及选源客户。 |
| 选择 | totals | QuoteTotalsV1 | 是 | 对应主体、来源、汇总各行，162–173 | 拒收 | 对草稿行和税源，核三项金额及行列合计。 |
| EngineeringQuoteSubjectV1（EngineeringQuoteContractV1.cs:11） | tenantId | Guid | 否 | 仅校页面身份与请求时序，未比对响应域 | 不拦截 | 无独立域原件，验非零 UUID。另按当前身份戳和请求序号隔离。 |
| EngineeringQuoteSubjectV1 | environmentId | Guid | 否 | 仅校页面身份与请求时序，未比对响应域 | 不拦截 | 无独立域原件，验非零 UUID。另按当前身份戳和请求序号隔离。 |
| EngineeringQuoteSubjectV1 | legalEntityKey | string | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | quoteId | Guid | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | offerKey | string | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | customerKey | string | 是 | 对来源中的客户键，不能独立核业务映射 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | lineId | Guid | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | quantity | decimal | 是 | 有限数并对 Number(行数量) | 缺失拒收，超精度值可能合并 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | unit | string | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | requiredDate | DateOnly | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 与当前根、正文工程行、客户及法人逐项比，数量为有限数并与规范数量文本相同。 |
| EngineeringQuoteSubjectV1 | bodyDigest | string | 是 | 只验摘要格式，直接显示 | 无效拒收，形似有效的错摘要未拦 | 服务端生成，无第二份原件，验摘要形状。 |
| EngineeringQuoteSubjectV1 | product | EngineeringSourceRefV1 | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 逐项对工程引用行产品、类型、正文模式及有无估算。 |
| EngineeringQuoteSubjectV1 | productType | string | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 逐项对工程引用行产品、类型、正文模式及有无估算。 |
| EngineeringQuoteSubjectV1 | mode | string | 是 | 对本单与工程行，标识按值，162–173 | 拒收 | 逐项对工程引用行产品、类型、正文模式及有无估算。 |
| EngineeringQuoteSubjectV1 | hasEstimate | bool | 是 | 等于是否有任一估算行 | 拒收 | 逐项对工程引用行产品、类型、正文模式及有无估算。 |
| QuoteCommandV1（FormalQuoteContractV1.cs:96） | operationId | Guid | 是 | 两侧非空、枚举或标识并递归比对，69–100、191–215 | 拒收 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | quoteId | Guid | 是 | 两侧非空、枚举或标识并递归比对，69–100、191–215 | 拒收 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | action | string | 是 | 两侧非空、枚举或标识并递归比对，69–100、191–215 | 拒收 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | ifMatch | string? | 是 | 除新建外必有，对请求，非复制还核根和修订 | 缺失拒收，新建正常空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | reason | string | 是 | 两侧非空、枚举或标识并递归比对，69–100、191–215 | 拒收 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | body | QuoteBodyV1? | 是 | 创建和保存另对结果正文，其余递归对原请求 | 创建或保存缺失拒收，其余可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | context | string? | 是 | 递归对原请求，未与来源交叉校验 | 正常可空，双缺不单独拒绝 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | engineering | QuoteEngineeringV1? | 是 | 送审核两个引用，递归对原请求 | 送审缺失拒收，其余可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | copyFrom | Guid? | 是 | 对原请求及相应动作回执 | 按动作必需，旧单号可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | copyVersion | long? | 是 | 对原请求及相应动作回执 | 按动作必需，旧单号可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | submissionId | Guid? | 是 | 对原请求及相应动作回执 | 按动作必需，旧单号可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | decisionId | Guid? | 是 | 对原请求及相应动作回执 | 按动作必需，旧单号可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | legacyNo | string? | 是 | 对原请求及相应动作回执 | 按动作必需，旧单号可空 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteCommandV1 | corrections | QuoteCorrectionV1[]? | 否 | 页面未发，递归比对仍可发现单侧非空值 | 空合法，无元素校验 | 与发出前冻结命令按键并集整体比，按动作核必填、互斥和可空分支。 |
| QuoteEngineeringV1（FormalQuoteContractV1.cs:93） | policy | EngineeringQuoteRefV1 | 是 | 对请求，校固定 Owner、用途和引用，裁定根等于本单 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| QuoteEngineeringV1 | finding | EngineeringQuoteRefV1 | 是 | 对请求，校固定 Owner、用途和引用，裁定根等于本单 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| EngineeringQuoteRefV1（EngineeringQuoteContractV1.cs:8） | owner | string | 是 | 非空，Owner、用途、UUID 和摘要格式，递归对命令 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| EngineeringQuoteRefV1 | id | Guid | 是 | 非空，Owner、用途、UUID 和摘要格式，递归对命令 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| EngineeringQuoteRefV1 | version | string | 是 | 非空，Owner、用途、UUID 和摘要格式，递归对命令 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| EngineeringQuoteRefV1 | digest | string | 是 | 非空，Owner、用途、UUID 和摘要格式，递归对命令 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| EngineeringQuoteRefV1 | purpose | string | 是 | 非空，Owner、用途、UUID 和摘要格式，递归对命令 | 拒收 | 送审两份引用逐字段与命令比，核 PLM.QuotePolicy、ENG.QUOTE、用途、非零 UUID、版本、摘要、政策产品及裁定根。 |
| QuoteCorrectionV1（FormalQuoteContractV1.cs:102） | referenceId | Guid | 否 | 随 corrections 递归，页面无此输入 | 双缺不另验 | 本页不生成更正。若命令带入则仅封存允许，验两项 UUID、摘要、理由并全比。 |
| QuoteCorrectionV1 | originalDigest | string | 否 | 随 corrections 递归，页面无此输入 | 双缺不另验 | 本页不生成更正。若命令带入则仅封存允许，验两项 UUID、摘要、理由并全比。 |
| QuoteCorrectionV1 | correctionKey | Guid | 否 | 随 corrections 递归，页面无此输入 | 双缺不另验 | 本页不生成更正。若命令带入则仅封存允许，验两项 UUID、摘要、理由并全比。 |
| QuoteCorrectionV1 | reason | string | 否 | 随 corrections 递归，页面无此输入 | 双缺不另验 | 本页不生成更正。若命令带入则仅封存允许，验两项 UUID、摘要、理由并全比。 |
| QuoteBodyV1（FormalQuoteContractV1.cs:59） | legalEntityKey | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | baseCd | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | staffCd | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | title | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | manualOriginReason | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | offerKey | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | mode | string | 是 | 必填及模式枚举，候选固定，回显和建保存按正文对 | 空或相应正文不符拒收，其余动作只验形状 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | customer | QuoteRefV1? | 是 | 可空，有值验 Main.BP，来源对正文 | 空草稿可收，来源未对应拒绝 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | currency | string? | 是 | 有来源时对来源，候选可选 | 无来源可空，有来源不符拒收 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | validUntilUtc | DateTimeOffset? | 是 | 候选固定，回显递归，主体对交付日，到期时刻按毫秒比 | 草稿可空，正式读未核期限完整性 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | requiredDate | DateOnly? | 是 | 候选固定，回显递归，主体对交付日，到期时刻按毫秒比 | 草稿可空，正式读未核期限完整性 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | terms | QuoteTermsV1 | Record | 须为非数组对象，候选固定，回显递归 | 整体缺失拒收，子项双缺未拦 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | lines | QuoteLineV1[] | 是 | 数组，行 ID 唯一，候选按顺序核行意图 | 缺失拒收，未限条数，正式空行未单独拒绝 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteBodyV1 | engineeringLineId | Guid? | 是 | 有值须在行中，候选固定，选择时对主体 | 草稿可空，选择找不到行拒收 | 新建、保存及请求回显对整份命令，评审至封存和后继对原稿。候选、复制的例外见上表。首次读核正文类型及内部关系。 |
| QuoteTermsV1（FormalQuoteContractV1.cs:30） | projectNoParent | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | projectNoChild | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | projectNoMaterial | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | contactPerson | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | deliveryLocation | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | deliveryDeadline | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | freight | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | paymentCondition | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | orderType | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | qtnNotes | string?[] | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | dimensionPrint | string? | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | calcNotes | string?[] | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | memo | string?[] | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteTermsV1 | printTotal | bool | 未逐项 | 候选及正文回显递归，写仅建保存对结果 | 单侧非空差异拒收，双缺不验槽数和类型 | 与完整正文一起比。首次读取无独立文案，核可空文本、三个固定长度数组和打印开关。 |
| QuoteLineV1（FormalQuoteContractV1.cs:53） | lineId | Guid | 是 | 非零唯一 UUID，对来源、金额和主体，候选固定 | 拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | displaySequence | int | 是 | 正安全整数，候选固定 | 缺失拒收，重复序号未核 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | itemName1 | string | 是 | 非空名称、布尔，候选固定 | 拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | itemName2 | string? | 是 | 候选固定，正文回显递归 | 可空，单侧非空差异拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | product | EngineeringSourceRefV1? | 是 | 有来源时对产品、类型和单位，候选可选 | 草稿可空，有来源不符拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | productType | string? | 是 | 有来源时对产品、类型和单位，候选可选 | 草稿可空，有来源不符拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | quantity | string? | 是 | 候选固定，有来源验十进制，工程行对主体 | 草稿可空，有来源缺失拒绝，未校数量范围 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | unit | string? | 是 | 有来源时对产品、类型和单位，候选可选 | 草稿可空，有来源不符拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | unitPrice | string? | 是 | 目录价要求产品、价格引用和非负数字串，来源对单价 | 草稿可空，来源不符拒收，未核精度及总价 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | priceSource | string? | 是 | 目录价要求产品、价格引用和非负数字串，来源对单价 | 草稿可空，来源不符拒收，未核精度及总价 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | priceRef | QuoteRefV1? | 是 | 目录价要求产品、价格引用和非负数字串，来源对单价 | 草稿可空，来源不符拒收，未核精度及总价 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | estimate | QuoteEstimateV1? | unknown | 只验是否存在，正文回显递归 | 可空，缺内部字段或与披露矛盾未拦 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | priceReason | string? | 是 | 人工价验非空依据，零价理由仅递归 | 人工依据缺失且有来源拒收，零价理由未单验 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | zeroPriceReason | string? | 是 | 人工价验非空依据，零价理由仅递归 | 人工依据缺失且有来源拒收，零价理由未单验 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | printTotal | bool | 是 | 非空名称、布尔，候选固定 | 拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteLineV1 | lineTerms | string? | 是 | 候选固定，正文回显递归 | 可空，单侧非空差异拒收 | 稳定行标识唯一，按正文全比。候选只允许换选源字段，复制重编行号并清空选源，其他值保持。首次读核类型与行内关系。 |
| QuoteRefV1（FormalQuoteContractV1.cs:11） | owner | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | 对完整原引用。独立验 Main.BP、Main.Price、Main.Base、Main.Staff、Main.Currency、Main.Tax、Main.ReviewPolicy、Main.UOM 或 FIN-FX-01 及对应用途、非零 UUID、版本与摘要。 |
| QuoteRefV1 | id | Guid | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | 对完整原引用。独立验 Main.BP、Main.Price、Main.Base、Main.Staff、Main.Currency、Main.Tax、Main.ReviewPolicy、Main.UOM 或 FIN-FX-01 及对应用途、非零 UUID、版本与摘要。 |
| QuoteRefV1 | version | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | 对完整原引用。独立验 Main.BP、Main.Price、Main.Base、Main.Staff、Main.Currency、Main.Tax、Main.ReviewPolicy、Main.UOM 或 FIN-FX-01 及对应用途、非零 UUID、版本与摘要。 |
| QuoteRefV1 | digest | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | 对完整原引用。独立验 Main.BP、Main.Price、Main.Base、Main.Staff、Main.Currency、Main.Tax、Main.ReviewPolicy、Main.UOM 或 FIN-FX-01 及对应用途、非零 UUID、版本与摘要。 |
| QuoteRefV1 | purpose | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | 对完整原引用。独立验 Main.BP、Main.Price、Main.Base、Main.Staff、Main.Currency、Main.Tax、Main.ReviewPolicy、Main.UOM 或 FIN-FX-01 及对应用途、非零 UUID、版本与摘要。 |
| EngineeringSourceRefV1（EngineeringMappingContractV1.cs:7） | owner | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | Main.Erp.ProductIdentity.v1 引用全比。来源、价格、工程主体与正文对应行一致。 |
| EngineeringSourceRefV1 | id | Guid | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | Main.Erp.ProductIdentity.v1 引用全比。来源、价格、工程主体与正文对应行一致。 |
| EngineeringSourceRefV1 | version | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | Main.Erp.ProductIdentity.v1 引用全比。来源、价格、工程主体与正文对应行一致。 |
| EngineeringSourceRefV1 | digest | string | 是 | 按用途验 Owner、非零标识、版本非空和摘要格式，能对照的引用递归等值 | 引用存在时必填，未校引用与外部原件 | Main.Erp.ProductIdentity.v1 引用全比。来源、价格、工程主体与正文对应行一致。 |
| QuoteEstimateV1（FormalQuoteContractV1.cs:49） | version | EstimateVersionRefV2 | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| QuoteEstimateV1 | controlRevision | long | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| QuoteEstimateV1 | slot | int | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| QuoteEstimateV1 | acceptedAssumptions | EstimatePriceBindingRefV2[] | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| QuoteEstimateV1 | disclosureDigest | string | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| QuoteEstimateV1 | sourceSetDigest | string | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 与行估算原件全比。首次读验版本、控制修订、档位、假设列表及两摘要，披露摘要另对封存披露。 |
| EstimateVersionRefV2（EstimateVersionContractV2.cs:32） | estimateId | Guid | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 对报价行估算版本全部三项，非零 UUID、正整数、摘要不得缺。 |
| EstimateVersionRefV2 | versionNo | long | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 对报价行估算版本全部三项，非零 UUID、正整数、摘要不得缺。 |
| EstimateVersionRefV2 | digest | string | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 对报价行估算版本全部三项，非零 UUID、正整数、摘要不得缺。 |
| EstimatePriceBindingRefV2（EstimateSheetPriceContractV2.cs:9） | bindingId | Guid | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 对行内假设全比。首次读无第二份假设，验绑定 UUID 和摘要。 |
| EstimatePriceBindingRefV2 | digest | string | 否 | 选用状态仅看 estimate 对象，回显随正文递归 | 单侧非空差异拒收，双缺或披露不对应未拦 | 对行内假设全比。首次读无第二份假设，验绑定 UUID 和摘要。 |
| QuoteSourcesV1（FormalQuoteContractV1.cs:24） | base | QuoteRefV1 | 是 | 只验各自引用，不验证代码和业务版本对应关系 | 拒收 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | staff | QuoteRefV1 | 是 | 只验各自引用，不验证代码和业务版本对应关系 | 拒收 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | customer | QuoteRefV1 | 是 | 等于正文客户，价格中 bpId 对客户标识 | 拒收 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | customerKey | string | 是 | 键和名称非空，选择时键对主体 | 缺失拒收，名称错配仍显示 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | customerDisplay | string | 是 | 键和名称非空，选择时键对主体 | 缺失拒收，名称错配仍显示 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | currency | QuoteRefV1 | 是 | 只验各自引用，不验证代码和业务版本对应关系 | 拒收 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | currencyCode | string | 是 | 与正文币种相同 | 拒收 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | priceDigits | int | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | minorDigits | int | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 保存对已选原件，评审至封存对原稿。首次选源核引用、客户、币种与精度范围，展示名无独立原件，核非空。 |
| QuoteSourcesV1 | tax | QuoteRefV1 | 是 | 只验各自引用，不验证代码和业务版本对应关系 | 拒收 | 冻结税源整体比。同税源同版对已保存税种、税率和摘要。首次核 Main.Tax、税种和规范税率，免税须零税率及零税额。 |
| QuoteSourcesV1 | taxKind | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 冻结税源整体比。同税源同版对已保存税种、税率和摘要。首次核 Main.Tax、税种和规范税率，免税须零税率及零税额。 |
| QuoteSourcesV1 | taxRate | string | 是 | 非负数字串，未与税种、行税额联算 | 缺失拒收，数值冲突未拦 | 冻结税源整体比。同税源同版对已保存税种、税率和摘要。首次核 Main.Tax、税种和规范税率，免税须零税率及零税额。 |
| QuoteSourcesV1 | policy | QuotePolicyV1 | 是 | 仅核政策引用 | 拒收 | 完整对原来源。首次核政策、稳定行、有效时刻和可空汇率，历史不以今天判过期。 |
| QuoteSourcesV1 | lines | QuoteLineSourceV1[] | 是 | 数量相同，按正文逐行找 UUID | 拒收 | 完整对原来源。首次核政策、稳定行、有效时刻和可空汇率，历史不以今天判过期。 |
| QuoteSourcesV1 | validUntil | DateTimeOffset | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 完整对原来源。首次核政策、稳定行、有效时刻和可空汇率，历史不以今天判过期。 |
| QuoteSourcesV1 | fx | QuoteFxBasisV1? | 是 | 非空时核根、版本、汇率及报价币种 | 允许空，未核基准币种和业务日 | 完整对原来源。首次核政策、稳定行、有效时刻和可空汇率，历史不以今天判过期。 |
| QuotePolicyV1（FormalQuoteContractV1.cs:20） | reference | QuoteRefV1 | 是 | 验 Main.ReviewPolicy 引用 | 拒收 | 原政策全比。首次核引用、三项开关和最少审批人数，行来源与政策不矛盾。 |
| QuotePolicyV1 | allowManualPrice | bool | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 原政策全比。首次核引用、三项开关和最少审批人数，行来源与政策不矛盾。 |
| QuotePolicyV1 | allowZeroPrice | bool | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 原政策全比。首次核引用、三项开关和最少审批人数，行来源与政策不矛盾。 |
| QuotePolicyV1 | allowNoEstimate | bool | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 原政策全比。首次核引用、三项开关和最少审批人数，行来源与政策不矛盾。 |
| QuotePolicyV1 | minimumApprovers | int | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 原政策全比。首次核引用、三项开关和最少审批人数，行来源与政策不矛盾。 |
| QuoteFxBasisV1（FormalQuoteContractV1.cs:18） | root | Guid | 是 | 非零 UUID 和 FIN-FX-01 的 RATE_VERSION 引用 | 拒收 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteFxBasisV1 | rateVersion | QuoteRefV1 | 是 | 非零 UUID 和 FIN-FX-01 的 RATE_VERSION 引用 | 拒收 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteFxBasisV1 | rate | string | 是 | 币种对正文，汇率只验数字串 | 格式错拒收，零汇率未拒 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteFxBasisV1 | baseCurrency | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteFxBasisV1 | quoteCurrency | string | 是 | 币种对正文，汇率只验数字串 | 格式错拒收，零汇率未拒 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteFxBasisV1 | businessDate | DateOnly | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 汇率全比。首次核根、FIN-FX-01、RATE_VERSION、正汇率、不同币种、报价币种和业务日。 |
| QuoteLineSourceV1（FormalQuoteContractV1.cs:22） | lineId | Guid | 是 | 逐行对正文与单位，121–141 | 拒收 | 按稳定行对产品、类型、单位和价格分支，另与冻结来源整份比。 |
| QuoteLineSourceV1 | product | EngineeringSourceRefV1 | 是 | 逐行对正文与单位，121–141 | 拒收 | 按稳定行对产品、类型、单位和价格分支，另与冻结来源整份比。 |
| QuoteLineSourceV1 | productType | string | 是 | 逐行对正文与单位，121–141 | 拒收 | 按稳定行对产品、类型、单位和价格分支，另与冻结来源整份比。 |
| QuoteLineSourceV1 | unit | QuoteUnitV1 | 是 | 逐行对正文与单位，121–141 | 拒收 | 按稳定行对产品、类型、单位和价格分支，另与冻结来源整份比。 |
| QuoteLineSourceV1 | price | QuotePriceV1? | 是 | 目录价必须有，其他价须为空 | 矛盾拒收，合法人工价及估算价可空 | 按稳定行对产品、类型、单位和价格分支，另与冻结来源整份比。 |
| QuoteUnitV1（FormalQuoteContractV1.cs:17） | reference | QuoteRefV1 | 是 | 验 Main.UOM 和正文单位 | 拒收 | 对正文单位与冻结来源，首次核 Main.UOM、维度和数量精度。 |
| QuoteUnitV1 | unitKey | string | 是 | 验 Main.UOM 和正文单位 | 拒收 | 对正文单位与冻结来源，首次核 Main.UOM、维度和数量精度。 |
| QuoteUnitV1 | dimension | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 对正文单位与冻结来源，首次核 Main.UOM、维度和数量精度。 |
| QuoteUnitV1 | quantityScale | int | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 对正文单位与冻结来源，首次核 Main.UOM、维度和数量精度。 |
| QuotePriceV1（FormalQuoteContractV1.cs:13） | reference | QuoteRefV1 | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | bpId | Guid | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | product | EngineeringSourceRefV1 | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | unit | string | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | currency | string | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | unitPrice | string | 是 | 分别对正文价格引用、客户、产品、单位、币种及单价 | 拒收 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | minimumQuantity | string | 否 | 未核数量区间与价格有效期 | 上限、截止日允许空，其他缺失或矛盾未拦 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | maximumQuantity | string? | 否 | 未核数量区间与价格有效期 | 上限、截止日允许空，其他缺失或矛盾未拦 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | validFrom | DateTimeOffset | 否 | 未核数量区间与价格有效期 | 上限、截止日允许空，其他缺失或矛盾未拦 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | validUntil | DateTimeOffset? | 否 | 未核数量区间与价格有效期 | 上限、截止日允许空，其他缺失或矛盾未拦 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuotePriceV1 | proof | QuoteRefV1 | 是 | 仅验 Main.Price 引用形状 | 缺失拒收，与实际价格依据的关系未核 | 对冻结来源全比。首次核价格引用、客户、产品、单位、币种、单价、区间、时刻和证明。上限及截止可空。 |
| QuoteTotalsV1（FormalQuoteContractV1.cs:64） | net | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteTotalsV1 | tax | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteTotalsV1 | gross | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteTotalsV1 | lines | QuoteLineTotalV1[] | 是 | 行数相等，每行金额有效且标识存在 | 拒收 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteLineTotalV1（FormalQuoteContractV1.cs:63） | lineId | Guid | 是 | 按 UUID 对正文行 | 拒收 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteLineTotalV1 | net | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteLineTotalV1 | tax | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteLineTotalV1 | gross | string | 是 | 分别验非负数字串，未对数量单价、净税合计、行头或舍入 | 缺失拒收，数值矛盾仍可展示 | 首次由服务端计算。逐行按非重复稳定行号核净税和，整单三列分别与行和比较，定点核精度及免税。 |
| QuoteEstimateDisclosureV1（FormalQuoteContractV1.cs:113） | lineId | Guid | 是 | 仅作循环键和显示路径，未与正文行、估算核对 | 错行不拦，缺子对象有渲染异常风险 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| QuoteEstimateDisclosureV1 | version | EstimateVersionRefV2 | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| QuoteEstimateDisclosureV1 | disclosure | EstimateDisclosureV2 | 是 | 仅作循环键和显示路径，未与正文行、估算核对 | 错行不拦，缺子对象有渲染异常风险 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| QuoteEstimateDisclosureV1 | evidence | EstimatePriceEvidenceRefV2 | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| QuoteEstimateDisclosureV1 | relation | EstimatePriceSourceRefV2 | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| QuoteEstimateDisclosureV1 | detail | EstimatePriceSourceRefV2 | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 与行估算稳定标识、完整版本及披露摘要、估算证据、报价关系根和明细逐项核对。 |
| EstimateDisclosureV2（EstimateVersionContractV2.cs:22） | declaredMaterialIdentityIds | Guid[] | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 首次披露无第二份明细，核三个 UUID 数组和未决项结构，不从内容重算摘要。 |
| EstimateDisclosureV2 | excludedMaterialIds | Guid[] | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 首次披露无第二份明细，核三个 UUID 数组和未决项结构，不从内容重算摘要。 |
| EstimateDisclosureV2 | manualUsageLineIds | Guid[] | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 首次披露无第二份明细，核三个 UUID 数组和未决项结构，不从内容重算摘要。 |
| EstimateDisclosureV2 | unresolvedFields | EstimateUnknownV2[] | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 首次披露无第二份明细，核三个 UUID 数组和未决项结构，不从内容重算摘要。 |
| EstimateDisclosureV2 | digest | string | 是 | 直接展示，未对 estimate.disclosureDigest | 错值照显，缺失可留白 | 等于对应行 estimate.disclosureDigest，双方必有。 |
| EstimateUnknownV2（EstimateVersionContractV2.cs:21） | path | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无独立未决项原件，核路径、原因、可空待澄清方。 |
| EstimateUnknownV2 | reason | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无独立未决项原件，核路径、原因、可空待澄清方。 |
| EstimateUnknownV2 | ownerToClarify | string? | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无独立未决项原件，核路径、原因、可空待澄清方。 |
| EstimatePriceEvidenceRefV2（EstimateSheetPriceContractV2.cs:8） | owner | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.EST 及对应估算根，证据摘要无第二份原件，只验格式。 |
| EstimatePriceEvidenceRefV2 | id | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.EST 及对应估算根，证据摘要无第二份原件，只验格式。 |
| EstimatePriceEvidenceRefV2 | digest | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.EST 及对应估算根，证据摘要无第二份原件，只验格式。 |
| EstimatePriceSourceRefV2（EstimateSheetPriceContractV2.cs:7） | owner | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.QTN，关系对报价根、明细对行，版本对封存版号，核固定用途。新生成摘要无第二份原件，验格式。 |
| EstimatePriceSourceRefV2 | id | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.QTN，关系对报价根、明细对行，版本对封存版号，核固定用途。新生成摘要无第二份原件，验格式。 |
| EstimatePriceSourceRefV2 | version | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.QTN，关系对报价根、明细对行，版本对封存版号，核固定用途。新生成摘要无第二份原件，验格式。 |
| EstimatePriceSourceRefV2 | digest | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.QTN，关系对报价根、明细对行，版本对封存版号，核固定用途。新生成摘要无第二份原件，验格式。 |
| EstimatePriceSourceRefV2 | purpose | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | Main.QTN，关系对报价根、明细对行，版本对封存版号，核固定用途。新生成摘要无第二份原件，验格式。 |
| EngineeringQuoteConditionV1（EngineeringQuoteContractV1.cs:20） | conditionId | string | 是 | 作为循环键及文案，未核业务归属 | 缺失或错文案未拦 | 无第二份工程条件，核条件标识、类别、文本、ENG.REV 及要求时点。 |
| EngineeringQuoteConditionV1 | kind | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无第二份工程条件，核条件标识、类别、文本、ENG.REV 及要求时点。 |
| EngineeringQuoteConditionV1 | text | string | 是 | 作为循环键及文案，未核业务归属 | 缺失或错文案未拦 | 无第二份工程条件，核条件标识、类别、文本、ENG.REV 及要求时点。 |
| EngineeringQuoteConditionV1 | owner | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无第二份工程条件，核条件标识、类别、文本、ENG.REV 及要求时点。 |
| EngineeringQuoteConditionV1 | requiredBefore | string | 否 | 未核，仅随对象传递或作差异展示 | 不拦截 | 无第二份工程条件，核条件标识、类别、文本、ENG.REV 及要求时点。 |
| QuotationDto（QuotationDto.cs:26） | qtnNo | string? | 是 | 创建时对 legacyNo，切单按传入旧单号分槽 | 非旧档可空，普通读取不核旧单号 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | refQtnNo | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | baseCd | string | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | staffCd | string | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | customerCd | string | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | customerName | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | projectNoParent | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | projectNoChild | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | projectNoMaterial | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | fscMgmtNo | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | fscChecklistDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | contactPerson | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | deliveryLocation | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | deliveryDeadline | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | freight | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | paymentCondition | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | validityPeriod | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | currencyCd | string? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | validUntilUtc | DateTimeOffset? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | orderType | string? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | orderDeliveryDate | DateTime? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | customerAcceptedAtUtc | DateTimeOffset? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | customerAcceptanceReference | string? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | customerAcceptedBy | string? | 否 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | qtnNotes | string?[] | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | dimensionPrint | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | calcNotes | string?[] | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | qtnIssueDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | calcIssueDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | totalAmount | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | printTotalFlg | bool | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | estimateCheckFlg | int | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | estimateCheckDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | masterConfirmFlg | int | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | masterConfirmDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | memo1 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | memo2 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | memo3 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | calcs | List<QuotationCalcDto> | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | details | List<QuotationDetailDto> | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | rowVersion | byte[]? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | createDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationDto | modifyDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续逐字段对冻结原件。首次无独立完整旧记录，验 DTO 类型、单号与附表归属，新建另对据点和业务员。 |
| QuotationCalcDto（QuotationDto.cs:101） | qtnCalcNo | string | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | estimateCheckFlg | int | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | estimateCheckDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | masterConfirmFlg | int | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | masterConfirmDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | qtnCalcDate | DateTime? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | customerProductName1 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | customerProductName2 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | estimateQty | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | confirmedUnitPrice | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | unit | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | amount | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationCalcDto | qtnDiv | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立计算原件，核字段类型及计算号一一关联，不反算历史金额。 |
| QuotationDetailDto（QuotationDto.cs:121） | detailNo | int | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | itemName1 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | itemName2 | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | quantity | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | unitPrice | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | unit | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | amount | decimal? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | printTotalFlg | bool | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuotationDetailDto | qtnCalcNo | string? | 是 | 随历史对象作版本差异，未对原表逐项核值 | 空槽合法，丢字段或行关系矛盾未拦 | 旧档后续整份比。首次无独立明细原件，核字段类型、明细号及可空计算号关联，不反算历史金额。 |
| QuoteLegacyFieldsV1（FormalQuoteContractV1.cs:119） | qtnNo | string | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyFieldsV1 | qtnNoMain | int | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyFieldsV1 | qtnNoBranch | int | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyFieldsV1 | acceptedContentSha256 | string? | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyFieldsV1 | calcs | QuoteLegacyCalcV1[] | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyFieldsV1 | details | QuoteLegacyLineV1[] | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyCalcV1（FormalQuoteContractV1.cs:117） | qtnNo | string | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyCalcV1 | qtnCalcNo | string | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyCalcV1 | fscManagementNo | string? | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyLineV1（FormalQuoteContractV1.cs:118） | qtnNo | string | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyLineV1 | detailNo | int | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
| QuoteLegacyLineV1 | qtnCalcNo | string? | 否 | 在 unknown 中仅随对象比较版本差异，未对原档或行关系 | 允许旧档空值，错关联未拦 | 与原稿附表整份比。首次核单号、主枝号、可空摘要及计算号、明细号和关联，FSC 可空。 |
