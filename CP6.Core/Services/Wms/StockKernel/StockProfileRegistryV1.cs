using CP6.Core.Services.Erp;
using static CP6.Core.Services.Wms.StockKernel.StockResourceStage;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockRelation(string Name, StockResourceStage Stage, int Order, StockResourceMode Mode,
    bool EnvironmentRows, bool Immutable = false);

internal static class StockProfileRegistryV1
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
