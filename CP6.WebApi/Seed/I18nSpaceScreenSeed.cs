using CP6.Entity.DomainModels;

namespace CP6.WebApi.Seed;

/// <summary>
/// 3D Space（库位建模/编码/发布/连接器/定位）业务错误码 E-SPACE-*/W-SPACE-* 词条（波4）。
/// 服务层抛 BizException("E-SPACE-xxx")（波4 Task3 起），BizExceptionMiddleware 按请求 culture 翻译为友好文案。
/// 中文来源：throw 站点内联消息 > docs/space/04-publish-contract.md §11 消息表（语义以代码/契约为准）。
/// 经 Program.cs 幂等合并（已存在的 key 跳过）。
/// </summary>
public static class I18nSpaceScreenSeed
{
    public static readonly Sys_Lang[] Items = new[]
    {
        // ── Space 主数据与首页（原 docs/seeds/space-i18n-seed.sql 手工种子）──
        // 必须进入应用启动的幂等种子，否则新环境只会把 key 原样渲染到页面。
        new Sys_Lang { LangKey = "space.common.status", ZhCN = "状态", ZhTW = "狀態", En = "Status", Ja = "状態", Ko = "상태" },
        new Sys_Lang { LangKey = "space.common.enabled", ZhCN = "启用", ZhTW = "啟用", En = "Enabled", Ja = "有効", Ko = "사용" },
        new Sys_Lang { LangKey = "space.common.disabled", ZhCN = "停用", ZhTW = "停用", En = "Disabled", Ja = "無効", Ko = "사용 안 함" },
        new Sys_Lang { LangKey = "space.common.action", ZhCN = "操作", ZhTW = "操作", En = "Actions", Ja = "操作", Ko = "작업" },
        new Sys_Lang { LangKey = "space.common.edit", ZhCN = "编辑", ZhTW = "編輯", En = "Edit", Ja = "編集", Ko = "편집" },
        new Sys_Lang { LangKey = "space.common.delete", ZhCN = "删除", ZhTW = "刪除", En = "Delete", Ja = "削除", Ko = "삭제" },
        new Sys_Lang { LangKey = "space.common.search", ZhCN = "查询", ZhTW = "查詢", En = "Search", Ja = "検索", Ko = "검색" },
        new Sys_Lang { LangKey = "space.common.clear", ZhCN = "重置", ZhTW = "重置", En = "Reset", Ja = "リセット", Ko = "초기화" },
        new Sys_Lang { LangKey = "space.common.cancel", ZhCN = "取消", ZhTW = "取消", En = "Cancel", Ja = "キャンセル", Ko = "취소" },
        new Sys_Lang { LangKey = "space.common.save", ZhCN = "保存", ZhTW = "儲存", En = "Save", Ja = "保存", Ko = "저장" },
        new Sys_Lang { LangKey = "space.common.confirm", ZhCN = "确认", ZhTW = "確認", En = "Confirm", Ja = "確認", Ko = "확인" },
        new Sys_Lang { LangKey = "space.common.confirmDelete", ZhCN = "确认删除？", ZhTW = "確認刪除？", En = "Confirm deletion?", Ja = "削除しますか？", Ko = "삭제하시겠습니까?" },
        new Sys_Lang { LangKey = "space.common.required", ZhCN = "必填项", ZhTW = "必填項", En = "Required", Ja = "必須項目", Ko = "필수 항목" },
        new Sys_Lang { LangKey = "space.common.success", ZhCN = "操作成功", ZhTW = "操作成功", En = "Done", Ja = "操作が完了しました", Ko = "완료되었습니다" },

        new Sys_Lang { LangKey = "space.site.title", ZhCN = "站点管理", ZhTW = "站點管理", En = "Sites", Ja = "拠点管理", Ko = "거점 관리" },
        new Sys_Lang { LangKey = "space.site.create", ZhCN = "新建站点", ZhTW = "新增站點", En = "New Site", Ja = "拠点を新規", Ko = "거점 신규" },
        new Sys_Lang { LangKey = "space.site.floors", ZhCN = "楼层", ZhTW = "樓層", En = "Floors", Ja = "フロア", Ko = "층" },
        new Sys_Lang { LangKey = "space.site.fld.code", ZhCN = "站点编码", ZhTW = "站點編碼", En = "Site Code", Ja = "拠点コード", Ko = "거점 코드" },
        new Sys_Lang { LangKey = "space.site.fld.name", ZhCN = "站点名称", ZhTW = "站點名稱", En = "Site Name", Ja = "拠点名", Ko = "거점명" },
        new Sys_Lang { LangKey = "space.site.fld.warehouseCd", ZhCN = "仓库编码", ZhTW = "倉庫編碼", En = "Warehouse Code", Ja = "倉庫コード", Ko = "창고 코드" },
        new Sys_Lang { LangKey = "space.site.fld.address", ZhCN = "地址", ZhTW = "地址", En = "Address", Ja = "住所", Ko = "주소" },
        new Sys_Lang { LangKey = "space.site.whDefault", ZhCN = "空=同站点编码", ZhTW = "空=同站點編碼", En = "Blank = same as Site Code", Ja = "空欄=拠点コードと同じ", Ko = "공백=거점 코드와 동일" },
        new Sys_Lang { LangKey = "space.site.whDefaultTip", ZhCN = "未指定，发布时默认取站点编码 {code}", ZhTW = "未指定，發佈時預設取站點編碼 {code}", En = "Unset; publish defaults to site code {code}", Ja = "未指定・発行時は拠点コード {code} を既定使用", Ko = "미지정, 게시 시 거점 코드 {code} 기본 사용" },
        new Sys_Lang { LangKey = "space.site.dlg.create", ZhCN = "新建站点", ZhTW = "新增站點", En = "New Site", Ja = "拠点の新規作成", Ko = "거점 신규 등록" },
        new Sys_Lang { LangKey = "space.site.dlg.edit", ZhCN = "编辑站点", ZhTW = "編輯站點", En = "Edit Site", Ja = "拠点の編集", Ko = "거점 편집" },

        new Sys_Lang { LangKey = "space.floor.title", ZhCN = "楼层管理", ZhTW = "樓層管理", En = "Floors", Ja = "フロア管理", Ko = "층 관리" },
        new Sys_Lang { LangKey = "space.floor.create", ZhCN = "新建楼层", ZhTW = "新增樓層", En = "New Floor", Ja = "フロア新規", Ko = "층 신규" },
        new Sys_Lang { LangKey = "space.floor.selectSite", ZhCN = "请选择站点", ZhTW = "請選擇站點", En = "Select site", Ja = "拠点を選択", Ko = "거점 선택" },
        new Sys_Lang { LangKey = "space.floor.pickSiteFirst", ZhCN = "请先选择站点", ZhTW = "請先選擇站點", En = "Select a site first", Ja = "先に拠点を選択してください", Ko = "먼저 거점을 선택하세요" },
        new Sys_Lang { LangKey = "space.floor.editor", ZhCN = "编辑画面", ZhTW = "編輯畫面", En = "Editor", Ja = "編集画面", Ko = "편집 화면" },
        new Sys_Lang { LangKey = "space.floor.fld.level", ZhCN = "层号", ZhTW = "樓層號", En = "Level", Ja = "階層", Ko = "층 번호" },
        new Sys_Lang { LangKey = "space.floor.fld.floorCode", ZhCN = "楼层编码", ZhTW = "樓層編碼", En = "Floor Code", Ja = "フロアコード", Ko = "층 코드" },
        new Sys_Lang { LangKey = "space.floor.fld.floorName", ZhCN = "楼层名称", ZhTW = "樓層名稱", En = "Floor Name", Ja = "フロア名", Ko = "층 이름" },
        new Sys_Lang { LangKey = "space.floor.fld.height", ZhCN = "层高 (mm)", ZhTW = "樓層高度 (mm)", En = "Height (mm)", Ja = "高さ (mm)", Ko = "높이 (mm)" },
        new Sys_Lang { LangKey = "space.floor.dlg.create", ZhCN = "新建楼层", ZhTW = "新增樓層", En = "New Floor", Ja = "フロア新規", Ko = "층 신규" },
        new Sys_Lang { LangKey = "space.floor.dlg.edit", ZhCN = "编辑楼层", ZhTW = "編輯樓層", En = "Edit Floor", Ja = "フロア編集", Ko = "층 편집" },

        new Sys_Lang { LangKey = "space.home.siteCount", ZhCN = "站点数", ZhTW = "站點數", En = "Sites", Ja = "サイト数", Ko = "사이트 수" },
        new Sys_Lang { LangKey = "space.home.floorCount", ZhCN = "楼层数", ZhTW = "樓層數", En = "Floors", Ja = "フロア数", Ko = "플로어 수" },
        new Sys_Lang { LangKey = "space.home.viewer3d", ZhCN = "3D", ZhTW = "3D", En = "3D", Ja = "3D", Ko = "3D" },
        new Sys_Lang { LangKey = "space.home.stacked", ZhCN = "全景", ZhTW = "全景", En = "Stacked", Ja = "全景", Ko = "전경" },
        new Sys_Lang { LangKey = "space.home.controlTower", ZhCN = "控制塔", ZhTW = "控制塔", En = "Control Tower", Ja = "コントロールタワー", Ko = "컨트롤 타워" },
        new Sys_Lang { LangKey = "space.home.noFloor", ZhCN = "暂无楼层", ZhTW = "尚無樓層", En = "No floors", Ja = "フロア未登録", Ko = "플로어 없음" },
        new Sys_Lang { LangKey = "space.home.empty", ZhCN = "暂无站点", ZhTW = "尚無站點", En = "No sites yet", Ja = "サイトがありません", Ko = "사이트가 없습니다" },
        new Sys_Lang { LangKey = "space.home.createSite", ZhCN = "去创建站点", ZhTW = "前往建立站點", En = "Create a site", Ja = "サイトを作成", Ko = "사이트 만들기" },

        // ── 主数据护栏（00 章 / 主数据服务）──
        new Sys_Lang { LangKey = "E-SPACE-001", ZhCN = "编码已存在", ZhTW = "編碼已存在", En = "Code already exists", Ja = "コードは既に存在します", Ko = "코드가 이미 존재합니다" },
        new Sys_Lang { LangKey = "E-SPACE-002", ZhCN = "参数校验失败", ZhTW = "參數校驗失敗", En = "Invalid parameters", Ja = "パラメータが不正です", Ko = "매개변수 검증에 실패했습니다" },
        new Sys_Lang { LangKey = "E-SPACE-003", ZhCN = "货架下仍有库位，不能删除", ZhTW = "貨架下仍有庫位，不能刪除", En = "Rack still has locations; cannot delete", Ja = "ラックにロケーションが残っており削除できません", Ko = "랙에 로케이션이 남아 있어 삭제할 수 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-004", ZhCN = "库位不存在或已发布码不可修改", ZhTW = "庫位不存在或已發布碼不可修改", En = "Location not found, or published code is immutable", Ja = "ロケーションが存在しないか、公開済みコードは変更できません", Ko = "로케이션이 없거나 게시된 코드는 변경할 수 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-006", ZhCN = "多边形至少需要 3 个顶点", ZhTW = "多邊形至少需要 3 個頂點", En = "Polygon needs at least 3 vertices", Ja = "ポリゴンには頂点が3つ以上必要です", Ko = "폴리곤은 정점이 3개 이상 필요합니다" },
        new Sys_Lang { LangKey = "E-SPACE-007", ZhCN = "存在下级节点，不能删除", ZhTW = "存在下級節點，不能刪除", En = "Child nodes exist; cannot delete", Ja = "下位ノードが存在するため削除できません", Ko = "하위 노드가 있어 삭제할 수 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-009", ZhCN = "数据已被他人修改，请刷新重试", ZhTW = "資料已被他人修改，請重新整理後重試", En = "Data was modified by another user; please refresh and retry", Ja = "データが他のユーザーにより変更されました。更新して再試行してください", Ko = "데이터가 다른 사용자에 의해 변경되었습니다. 새로 고침 후 다시 시도하세요" },

        // ── 编码规则预检 / 编码引擎（03 章）──
        new Sys_Lang { LangKey = "E-SPACE-301", ZhCN = "未找到可用的编码规则", ZhTW = "未找到可用的編碼規則", En = "No code rule found", Ja = "利用可能なコード規則が見つかりません", Ko = "사용 가능한 코드 규칙을 찾을 수 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-302", ZhCN = "存在多条编码规则但未指定默认", ZhTW = "存在多條編碼規則但未指定預設", En = "Multiple code rules exist but none is set as default", Ja = "複数のコード規則がありますが既定が未指定です", Ko = "코드 규칙이 여러 개이나 기본값이 지정되지 않았습니다" },
        new Sys_Lang { LangKey = "E-SPACE-303", ZhCN = "编码规则缺少可区分库区的字段段", ZhTW = "編碼規則缺少可區分庫區的欄位段", En = "Code rule lacks a segment to distinguish zones", Ja = "コード規則にゾーンを識別できるセグメントがありません", Ko = "코드 규칙에 존을 구분할 세그먼트가 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-304", ZhCN = "编码重复（批内重复或与既有编码冲突）", ZhTW = "編碼重複（批內重複或與既有編碼衝突）", En = "Duplicate code (within batch or conflicts with an existing code)", Ja = "コードが重複しています（バッチ内または既存と競合）", Ko = "코드가 중복됩니다(배치 내 또는 기존과 충돌)" },
        new Sys_Lang { LangKey = "E-SPACE-305", ZhCN = "巷道字段段未标记为可选", ZhTW = "巷道欄位段未標記為可選", En = "Aisle segment is not marked optional", Ja = "通路セグメントが任意に設定されていません", Ko = "통로 세그먼트가 선택 항목으로 표시되지 않았습니다" },
        new Sys_Lang { LangKey = "E-SPACE-306", ZhCN = "编码规则缺少库位粒度字段段", ZhTW = "編碼規則缺少庫位粒度欄位段", En = "Code rule lacks location-level segments", Ja = "コード規則にロケーション粒度のセグメントがありません", Ko = "코드 규칙에 로케이션 단위 세그먼트가 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-307", ZhCN = "存在空码或重复码，无法发布", ZhTW = "存在空碼或重複碼，無法發布", En = "Empty or duplicate codes exist; cannot publish", Ja = "空コードまたは重複コードがあり公開できません", Ko = "빈 코드 또는 중복 코드가 있어 게시할 수 없습니다" },

        // ── 发布 / 停用 / 删除护栏（04 章 §11）──
        new Sys_Lang { LangKey = "E-SPACE-401", ZhCN = "库位仍有库存，不能停用", ZhTW = "庫位仍有庫存，不能停用", En = "Location still has stock; cannot deactivate", Ja = "ロケーションに在庫が残っており無効化できません", Ko = "로케이션에 재고가 남아 있어 비활성화할 수 없습니다" },
        new Sys_Lang { LangKey = "SPACE_LOCATION_REFERENCED", ZhCN = "库位已有正式引用，不能改码、改挂或删除。请保留原库位并核对来源。", En = "This location is referenced. Keep its code and assignment and check the source before removing it." },
        new Sys_Lang { LangKey = "E-SPACE-402", ZhCN = "该巷道下有已发布库位，不能直接删除（可用 mode=deactivate|rehome）", ZhTW = "該巷道下有已發布庫位，不能直接刪除（可用 mode=deactivate|rehome）", En = "Aisle has published locations; cannot delete directly (use mode=deactivate|rehome)", Ja = "通路に公開済みロケーションがあり直接削除できません（mode=deactivate|rehome を使用）", Ko = "통로에 게시된 로케이션이 있어 직접 삭제할 수 없습니다(mode=deactivate|rehome 사용)" },
        new Sys_Lang { LangKey = "E-SPACE-403", ZhCN = "该货架下有已发布库位，请先停用（或 mode=deactivate|rehome）", ZhTW = "該貨架下有已發布庫位，請先停用（或 mode=deactivate|rehome）", En = "Rack has published locations; deactivate them first (or mode=deactivate|rehome)", Ja = "ラックに公開済みロケーションがあります。先に無効化してください（または mode=deactivate|rehome）", Ko = "랙에 게시된 로케이션이 있습니다. 먼저 비활성화하세요(또는 mode=deactivate|rehome)" },
        new Sys_Lang { LangKey = "E-SPACE-405", ZhCN = "站点编码超过 10 字符且未配置 WarehouseCd 映射，无法发布/停用", ZhTW = "站點編碼超過 10 字元且未設定 WarehouseCd 對應，無法發布/停用", En = "Site code exceeds 10 chars with no WarehouseCd mapping; cannot publish/deactivate", Ja = "サイトコードが10文字を超え WarehouseCd マッピング未設定のため公開/無効化できません", Ko = "사이트 코드가 10자를 초과하고 WarehouseCd 매핑이 없어 게시/비활성화할 수 없습니다" },
        new Sys_Lang { LangKey = "E-SPACE-406", ZhCN = "站点下存在已发布库位，不可修改站点编码/仓库码（WMS 锚）", ZhTW = "站點下存在已發布庫位，不可修改站點編碼/倉庫碼（WMS 錨）", En = "Site has published locations; site code / warehouse code cannot be changed (WMS anchor)", Ja = "公開済みロケーションが存在するため、サイトコード/倉庫コードは変更できません", Ko = "게시된 로케이션이 있어 사이트 코드/창고 코드를 변경할 수 없습니다(WMS 앵커)" },
        new Sys_Lang { LangKey = "E-SPACE-407", ZhCN = "目标巷道不存在，或与货架不在同一库区", ZhTW = "目標巷道不存在，或與貨架不在同一庫區", En = "Target aisle not found, or not in the same zone as the rack", Ja = "移動先の通路が存在しないか、ラックと同じゾーンにありません", Ko = "대상 통로가 없거나 랙과 같은 존에 있지 않습니다" },
        new Sys_Lang { LangKey = "E-SPACE-408", ZhCN = "已发布库位不可删除，请先停用", ZhTW = "已發布庫位不可刪除，請先停用", En = "Published locations cannot be deleted; deactivate first", Ja = "公開済みロケーションは削除できません。先に無効化してください", Ko = "게시된 로케이션은 삭제할 수 없습니다. 먼저 비활성화하세요" },

        // ── 连接器（05 章）──
        new Sys_Lang { LangKey = "E-SPACE-501", ZhCN = "连接器编码已存在", ZhTW = "連接器編碼已存在", En = "Connector code already exists", Ja = "コネクタコードは既に存在します", Ko = "커넥터 코드가 이미 존재합니다" },
        new Sys_Lang { LangKey = "E-SPACE-502", ZhCN = "连接器不存在", ZhTW = "連接器不存在", En = "Connector not found", Ja = "コネクタが存在しません", Ko = "커넥터가 없습니다" },

        // ── 定位（06 章）──
        new Sys_Lang { LangKey = "E-SPACE-601", ZhCN = "未找到该编码对应的库位", ZhTW = "未找到該編碼對應的庫位", En = "No location found for this code", Ja = "このコードに該当するロケーションが見つかりません", Ko = "이 코드에 해당하는 로케이션을 찾을 수 없습니다" },

        // ── E00-S04 执行边界 / 审计查询稳定错误码 ──
        new Sys_Lang { LangKey = "SPACE_AUTHENTICATION_REQUIRED", ZhCN = "请先登录后访问空间功能", ZhTW = "請先登入後存取空間功能", En = "Authentication is required to access Space", Ja = "Space へのアクセスにはログインが必要です", Ko = "Space에 접근하려면 로그인이 필요합니다" },
        new Sys_Lang { LangKey = "SPACE_ACTOR_CONTEXT_REQUIRED", ZhCN = "当前用户上下文不可用", ZhTW = "目前使用者上下文不可用", En = "The current user context is unavailable", Ja = "現在のユーザーコンテキストを利用できません", Ko = "현재 사용자 컨텍스트를 사용할 수 없습니다" },
        new Sys_Lang { LangKey = "SPACE_TENANT_CONTEXT_REQUIRED", ZhCN = "当前租户上下文不可用", ZhTW = "目前租戶上下文不可用", En = "The current tenant context is unavailable", Ja = "現在のテナントコンテキストを利用できません", Ko = "현재 테넌트 컨텍스트를 사용할 수 없습니다" },
        new Sys_Lang { LangKey = "SPACE_EXTERNAL_SUBJECT_DENIED", ZhCN = "此外部身份不可访问空间功能", ZhTW = "此外部身分不可存取空間功能", En = "This external identity cannot access Space", Ja = "この外部 ID は Space にアクセスできません", Ko = "이 외부 ID는 Space에 접근할 수 없습니다" },
        new Sys_Lang { LangKey = "SPACE_AUDIT_READ_FORBIDDEN", ZhCN = "没有查看空间审计记录的权限", ZhTW = "沒有檢視空間稽核記錄的權限", En = "Permission to view Space audit records is required", Ja = "Space 監査記録を表示する権限がありません", Ko = "Space 감사 기록을 볼 권한이 없습니다" },
        new Sys_Lang { LangKey = "SPACE_CORRELATION_ID_INVALID", ZhCN = "关联编号格式无效", ZhTW = "關聯編號格式無效", En = "The correlation identifier is invalid", Ja = "相関 ID の形式が無効です", Ko = "상관관계 ID 형식이 올바르지 않습니다" },
        new Sys_Lang { LangKey = "SPACE_AUDIT_UNAVAILABLE", ZhCN = "空间审计服务暂时不可用", ZhTW = "空間稽核服務暫時無法使用", En = "The Space audit service is temporarily unavailable", Ja = "Space 監査サービスは一時的に利用できません", Ko = "Space 감사 서비스를 일시적으로 사용할 수 없습니다" },
        new Sys_Lang { LangKey = "SPACE_OPERATION_OUTCOME_UNKNOWN", ZhCN = "操作结果暂时无法确认，请使用关联编号查询", ZhTW = "操作結果暫時無法確認，請使用關聯編號查詢", En = "The operation result cannot be confirmed; use the correlation identifier to check", Ja = "操作結果を確認できません。相関 ID で確認してください", Ko = "작업 결과를 확인할 수 없습니다. 상관관계 ID로 확인하세요" },
        new Sys_Lang { LangKey = "SPACE_AUDIT_QUERY_RANGE_INVALID", ZhCN = "审计查询时间范围无效", ZhTW = "稽核查詢時間範圍無效", En = "The audit query time range is invalid", Ja = "監査照会の期間が無効です", Ko = "감사 조회 기간이 올바르지 않습니다" },
        new Sys_Lang { LangKey = "SPACE_AUDIT_QUERY_DISABLED", ZhCN = "空间审计查询当前未开放", ZhTW = "空間稽核查詢目前未開放", En = "Space audit queries are currently unavailable", Ja = "Space 監査照会は現在利用できません", Ko = "Space 감사 조회는 현재 사용할 수 없습니다" },

        // ── 警告类：WMS 同步停用未生效（04 章 §11，v1.1）──
        new Sys_Lang { LangKey = "W-SPACE-404", ZhCN = "停用未生效：WMS 侧仍有库存", ZhTW = "停用未生效：WMS 側仍有庫存", En = "Deactivation not applied: WMS still has stock", Ja = "無効化は未反映：WMS 側に在庫が残っています", Ko = "비활성화 미적용: WMS에 재고가 남아 있습니다" },

        new Sys_Lang { LangKey = "LOCATION_NOT_INITIALIZED", ZhCN = "库位仍处于初始化隔离，核对正式启用状态后再操作。", ZhTW = "庫位仍處於初始化隔離，請核對正式啟用狀態後再操作。", En = "This location is quarantined. Check its activation status before continuing.", Ja = "ロケーションは初期化隔離中です。有効化の状態を確認してください。", Ko = "위치가 초기화 격리 상태입니다. 계속하기 전에 활성화 상태를 확인하세요." },

        // ── 货场分析 / 控制塔（P2.5）──
        new Sys_Lang { LangKey = "W-SPACE-701", ZhCN = "WMS 实时数据暂不可用，页面已降级显示", ZhTW = "WMS 即時資料暫不可用，頁面已降級顯示", En = "Live WMS data is temporarily unavailable; the view is degraded", Ja = "WMS リアルタイムデータを取得できないため縮退表示しています", Ko = "WMS 실시간 데이터를 사용할 수 없어 축소 표시 중입니다" },
        new Sys_Lang { LangKey = "W-SPACE-702", ZhCN = "实时连接已断开，重连后将自动校准", ZhTW = "即時連線已中斷，重新連線後將自動校準", En = "The live connection is offline and will reconcile after reconnecting", Ja = "リアルタイム接続が切断されました。再接続後に自動補正します", Ko = "실시간 연결이 끊겼으며 재연결 후 자동 보정됩니다" },
        new Sys_Lang { LangKey = "W-SPACE-703", ZhCN = "库容配置缺失、冲突或已超容，请检查库位容量与单位", ZhTW = "庫容設定缺失、衝突或已超容，請檢查庫位容量與單位", En = "Capacity is missing, conflicting, or exceeded; check the location capacity and unit", Ja = "容量設定の欠落・不整合または超過があります。ロケーション容量と単位を確認してください", Ko = "용량 설정이 누락·충돌했거나 초과되었습니다. 로케이션 용량과 단위를 확인하세요" },
        new Sys_Lang { LangKey = "W-SPACE-704", ZhCN = "ABC 快照尚未生成或已经过期", ZhTW = "ABC 快照尚未產生或已經過期", En = "The ABC snapshot is missing or stale", Ja = "ABC スナップショットが未作成、または期限切れです", Ko = "ABC 스냅샷이 없거나 오래되었습니다" },
    };
}
