using CP6.Core.Services.Erp;
using static CP6.Core.Services.Wms.StockKernel.StockResourceStage;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockRelation(string Name, StockResourceStage Stage, int Order, StockResourceMode Mode,
    bool EnvironmentRows, bool Immutable = false);

internal static partial class StockProfileRegistryV1
{
    internal const string Source = "SIMULATED-SOURCE";
    internal const string Transfer = "WMS_TRANSFER";
    internal const string Version = "stock-rep-direct-move/1";
    private const StockResourceMode X = StockResourceMode.Exclusive, S = StockResourceMode.Shared;

    // 每项对应原数据库关系。关系锁同时封锁空谓词上的 INSERT/UPDATE/DELETE 和部署 DDL。
    // 本地开账母目录与出生根仅适用于明确登记的模拟来源。真实 DEL/FUL 的 F−1/F0 由原 Owner 提供。
    internal static readonly StockRelation[] Relations =
    [
        new("cp6_stock_move_v1.openings", Catalogue, 1, X, true, true),
        new("cp6_stock_move_v1.roots", Movement, 1, X, true, true),
        new("cp6_stock_move_v1.decisions", Canonical, 1, X, true, true),
        new("cp6_transfer_root_v1.requests", Canonical, 2, X, true, true),
        new("cp6_replenish_v1.prepare_registrations", Canonical, 3, S, true, true),
        new("cp6_scope_authorization_v1.environment", Scope, 1, S, false),
        new("cp6_scope_authorization_v1.fences", Scope, 2, X, false),
        new("cp6_stock_move_v1.locations", Scope, 3, X, true),
        new("cp6_stock_move_v1.writer_bindings", Detail, 1, S, true),
        new("cp6_stock_move_v1.capacities", Detail, 2, X, true),
        new("cp6_stock_move_v1.root_heads", Detail, 3, X, true),
        new("cp6_stock_move_v1.slices", Detail, 4, X, true),
        new("cp6_stock_move_v1.claim_bindings", Detail, 5, S, true),
        new("cp6_transfer_root_v1.source_ranges", Detail, 6, S, true, true),
        new("cp6_transfer_root_v1.devices", Detail, 7, S, true),
        new("cp6_transfer_root_v1.occurrences", Detail, 8, S, true, true),
        new("cp6_transfer_root_v1.heads", Detail, 9, X, true),
        new("cp6_replenish_v1.current_observations", Detail, 10, X, true),
        new("cp6_replenish_v1.observations", Detail, 11, X, true, true),
        new("cp6_replenish_v1.order_heads", Detail, 12, X, true),
        new("cp6_stock_move_v1.events", LocalTerminal, 1, X, true, true),
        new("cp6_transfer_root_v1.events", LocalTerminal, 2, X, true, true),
        new("cp6_replenish_v1.documents", LocalTerminal, 3, X, true, true),
        new("cp6_replenish_v1.order_versions", LocalTerminal, 4, X, true, true),
        new("cp6_replenish_v1.events", LocalTerminal, 5, X, true, true),
        new("cp6_replenish_v1.commands", LocalTerminal, 6, X, true, true)
    ];

    // 继承的 X 关系门另列原触发器。空集合也是明确登记，后来加入的关系须先核对其完整集合。
    internal static string? FenceTriggers(string relation)
    {
        const string row = "FOR EACH ROW";
        const string statement = "FOR EACH STATEMENT";
        string Trigger(string name, string timing, string level, string function, string digest) =>
            $"{name}:O:CREATE TRIGGER {name} {timing} ON {relation} {level} EXECUTE FUNCTION {function}:{digest}";
        var rowVersion = Trigger("cp6_rowversion_v1", "BEFORE INSERT OR UPDATE", row,
            "cp6_storage_core.set_rowversion_v1()", "c6ba0e8a90a8804307da82bc71a81518ace35cf33148d6be6fc8a88843f4bd36");
        string Warehouse(string column) => Trigger("warehouse_draft_use", "BEFORE INSERT OR UPDATE", row,
            $"cp6_warehouse_draft_v1.use_guard('{column}')", "18aacd2c6a9bbd1f64df78e1d4b4fd40c81e1487915dcedd011d0236ecf9fe6f");
        string Location(string column) => Trigger("location_draft_unscoped", "BEFORE INSERT OR UPDATE", row,
            $"cp6_location_draft_v1.unscoped_use('{column}')", "e9b24fe9b39dcd39871dbc10bf41f0b3505b0f0ceda11b6b2f8789ea267fe371");
        string StockAuthority(string timing) => Trigger("stock_ordinary_authority_v1", timing, statement,
            "cp6_stock_ordinary_authority_v1.before_write()", "cd3064b1454b57456fd0242ea439bb55a14314b3370ce950baaf100d5fbab8d8");
        string CreditEpoch(string name) => Trigger(name, "BEFORE INSERT OR DELETE OR UPDATE", row,
            "cp6_fin_credit_v1.fence_legacy()", "e8558a5ae2e2033c4b458fffe24b7d45e1ec4e037271364a9da512595fe976fe");
        string SchedulingWriter() => Trigger("sched_writer", "BEFORE INSERT OR DELETE OR UPDATE", row,
            "cp6_scheduling_v1.reject_legacy_writer()", "843c254ed3fd88c9d20c28d18e303007969bb642c6e7406c2f704320812ffc2f");
        string Set(params string[] entries) => string.Join(",", entries);

        return relation switch
        {
            StockProfileExecutorV1.Auth or "public.\"T_MesSequence\"" => "",
            "public.\"T_DefectRecord\"" or "public.\"T_MachineDowntime\"" or "public.\"T_MaterialShortage\"" or
            "public.\"T_OeeDaily\"" or
            "public.\"T_OrderMaterial\"" or "public.\"T_OrderProcess\"" or "public.\"T_OrderProcessNote\"" or
            "public.\"T_ProductionResult\"" or "public.\"T_QcInspection\"" or "public.\"T_QcInspectionItem\"" or
            "public.\"T_QualityInspection\"" or "public.\"T_QualityInspectionItem\"" or "public.\"T_ShippingPackage\"" or
            "public.\"T_WorkOrderMaterial\"" => rowVersion,
            "public.\"T_InboundOrder\"" or "public.\"T_InboundReceipt\"" or "public.\"T_OutboundOrder\"" or
            "public.\"T_OutboundOrderDetail\"" or "public.\"T_ReplenishOrder\"" or "public.\"T_StockTakeDetail\"" =>
                Set(rowVersion, Warehouse("WarehouseCd")),
            "public.\"T_StockTake\"" => Set(rowVersion, Warehouse("TargetWarehouseCd")),
            "public.\"T_InboundOrderDetail\"" => Set(rowVersion, Location("ExpectedLocationCd")),
            "public.\"T_InboundReceiptDetail\"" => Set(rowVersion, Location("LocationCd")),
            "public.\"T_StockTransaction\"" => Set(rowVersion, StockAuthority("BEFORE INSERT"), Warehouse("WarehouseCd")),
            "public.\"T_WmsSequence\"" => Set(rowVersion, StockAuthority("BEFORE INSERT OR UPDATE")),
            // 补货只对这些关系加表锁，不执行订单或工单行写入。按目录的 C 排序登记各表完整的行触发器集合。
            "public.\"T_Order\"" => Set(rowVersion, CreditEpoch("credit_order_epoch")),
            "public.\"T_OrderDetail\"" => Set(rowVersion, CreditEpoch("credit_line_epoch")),
            "public.\"T_WorkOrder\"" => Set(rowVersion,
                Trigger("mes_work_order_current_admission", "BEFORE UPDATE OF \"Status\"", row,
                    "cp6_mes_work_order_release_v1.guard_legacy_status()", "7243671ee0975d39cfbdc9e27df7cf02270e02266677c171334c99739c3ea264"),
                Trigger("mes_work_order_intake_legacy_write", "BEFORE DELETE OR UPDATE", row,
                    "cp6_mes_work_order_intake_v1.guard_legacy_write()", "9b7ba01e217be9a9cb46807b24f77f4045047a2e6b320ee905f26e15fcfe8100"),
                SchedulingWriter()),
            "public.\"T_WorkOrderProcess\"" => Set(rowVersion, SchedulingWriter()),
            "public.\"M_Machine\"" => Set(rowVersion,
                Trigger("resource_source_capture", "AFTER INSERT OR DELETE OR UPDATE", row, "cp6_resource_source_v1.record_change('MACHINE')",
                    "eb10ab71ecf52b8b3f2c821697429489651a99570470f4f7bb102f96989abf5b"),
                Trigger("resource_source_no_truncate", "BEFORE TRUNCATE", statement, "cp6_resource_source_v1.immutable()",
                    "36a10674ca23d2d9b10d3a320e0ffa42ad14661b7da34330789b4b97e6c64460"),
                Trigger("zz_engineering_baseline_source", "BEFORE INSERT OR DELETE OR UPDATE OR TRUNCATE", statement,
                    "cp6_engineering_baseline_v1.source_before_write('resource')", "71a70bb73c9d1f51822c18febf3a58bc200a79d6ab81e587eeba07a02628ea0d")),
            "cp6_scope_authorization_v1.fences" => Set(
                Trigger("oa_conn_cancel_dispatch", "AFTER UPDATE OF enabled", row + " WHEN ((old.enabled AND (NOT new.enabled)))",
                    "cp6_oa_conn_v1.request_dispatch_cancellation()", "b207804b2804da19e8b948cfdc0da1f45e8690fc3c3fec5513b02965dbef32ba"),
                Trigger("scope_fence_advance", "BEFORE INSERT OR UPDATE", row, "cp6_scope_authorization_v1.advance()",
                    "334f979189305b230673225bc1a41ed281af9252aad2152b6094aafaddc524f6"),
                Trigger("scope_fence_gate", "BEFORE INSERT OR UPDATE", statement, "cp6_authentication_v1.before_change()",
                    "75e0a3dc4eb95d9571a7c3b32df27fa18442f93aec4516ca1a4ad49e47bdd4d5"),
                Trigger("scope_fence_no_delete", "BEFORE DELETE OR TRUNCATE", statement, "cp6_scope_authorization_v1.immutable()",
                    "f8a3d336b73a43ac17508775916d556aa14bb2a66c411ea93c71ac97d7d96a37")),
            _ => null
        };
    }

    // 本版本核准的原生 FK、唯一索引、约束和重写规则。登记源是既有迁移在 PostgreSQL 上的目录定义。
    internal const string ExpectedStorage = "3939acfe6899daf2055eb05a2060df5e660064b953ac06bef561115bdf14cac1";
    internal const string StorageDefinitions = """
        WITH objects AS (
         SELECT n.nspname||'.'||c.relname AS rel,'constraint/'||k.conname||'/'||pg_get_constraintdef(k.oid)||'/'||k.convalidated::text AS definition
         FROM pg_constraint k JOIN pg_class c ON c.oid=k.conrelid JOIN pg_namespace n ON n.oid=c.relnamespace
         UNION ALL
         SELECT n.nspname||'.'||c.relname,'index/'||pg_get_indexdef(i.indexrelid)||'/'||i.indisvalid::text||'/'||i.indisready::text
         FROM pg_index i JOIN pg_class c ON c.oid=i.indrelid JOIN pg_namespace n ON n.oid=c.relnamespace
         UNION ALL
         SELECT n.nspname||'.'||c.relname,'rule/'||pg_get_ruledef(r.oid) FROM pg_rewrite r JOIN pg_class c ON c.oid=r.ev_class JOIN pg_namespace n ON n.oid=c.relnamespace
        )
        SELECT encode(sha256(convert_to(string_agg(rel||'/'||definition,E'\n' ORDER BY rel COLLATE "C",definition COLLATE "C"),'UTF8')),'hex') AS "Value"
        FROM objects WHERE rel=ANY(@governed)
        """;

    internal sealed record Writer(string Entry,string Target,string Predicate,string Enforcement);
    internal static readonly Writer[] Writers =
    [
        new("StockMovementService.Apply/Move/v1/v2/WithinOwner","public.T_Stock","tenant/warehouse/location/product","stock_root_writer"),
        new("StockCreationWriterStorageV2.note_insert","public.T_Stock","AFTER INSERT on original tenant/stock id","stock_root_writer before optional V2 creation audit"),
        new("QC/Bridge/worker/standalone/raw DML","public.T_Stock","OLD or NEW tenant/warehouse/location/product","stock_root_writer"),
        new("StockDirectMove.OpenSimulation","cp6_stock_move_v1.openings","tenant/environment/opening","immutable+writer_bindings"),
        new("Transfer.Complete/Stop","cp6_stock_move_v1.decisions","tenant/environment/canonical or operation","native+head/capacity CAS"),
        new("Replenish.Execution","cp6_replenish_v1.commands","tenant/environment/actor/command","native+original order revision"),
        new("Transfer.Event","cp6_transfer_root_v1.events","tenant/environment/canonical/event","native+original request")
    ];

    internal static readonly string[] Unmanaged =
    [
        "FUL", "DEL", "OUT", "RSV", "RMA", "IN", "QA", "MASTER", "PLM", "MAT", "EXEC", "OUTPUT",
        "IMPORT", "MANUAL", "WORKER", "MIGRATION", "CUTOVER", "REPAIR"
    ];

    internal static void RequireAdapter(StockMoveInputV1 input, IEnumerable<StockOpeningRootV1> roots)
    {
        if (input.SourceDemandRef.Owner != Transfer || input.StageRef.Owner != Transfer ||
            roots.Any(root => root.SourceRef.Owner != Source))
            throw Unproven();
    }

    internal static OrderPriceCorrectionException Unproven() => new("LOCK_PLAN_UNPROVEN", 422);
    internal static OrderPriceCorrectionException Changed() => new("LOCK_PLAN_CHANGED", 412);
    internal static OrderPriceCorrectionException NativeRequired() => new("NATIVE_UOW_UNPROVEN", 503);
}
