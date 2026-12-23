using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Oa;

/// <summary>Closed deployment identities. SQL identifiers and credential destinations are
/// selected here, never from a business body, receipt URL or arbitrary configuration string.</summary>
public sealed class ApprovalBusinessProfileV2
{
    public const string ToolOwner="Main.Wms.ToolDisposition.v1",DocumentOwner="Main.Plm.ControlledDocument.v1";
    public const string RequirementSetOwner="Main.Plm.RequirementSet.v1";
    public const string LocationRuleOwner="Main.Wms.LocationRuleProposal.v1";
    public const string QuoteOwner = "Main.QTN";
    public const string QuoteBizType = "ERP_QUOTE_REVIEW";
    public const string QuoteKind = "QUOTE_DRAFT_REVISION";
    public const string IterationOwner="Main.Plm.EngineeringIteration.v1";
    public const string AssetOwner = "Finance Asset";
    public const string AssetBizType = "FinAsset";
    public const string AssetCategoryKind = "CATEGORY_RELEASE";
    public const string AssetCardKind = "ACTIVATE";
    public const string AssetSnapshotSchema = "asset.approval/1.0";
    internal const string AssetWithdrawalOwner = "Finance Asset Withdrawal";
    public const string AssetDecisionRoute = "/internal/finance-asset/approval-results/v2";
    public const string AssetApplicationRoute = "/internal/finance-asset/approval-application-streams/";
    internal static ApprovalBusinessProfileV2 ForAssetSubmission(string kind) => kind is AssetCategoryKind or AssetCardKind
        ? new(AssetOwner, kind) : throw new ArgumentOutOfRangeException(nameof(kind));

    public const string BudgetOwner = "Main Finance";
    public const string BudgetBizType = "A5_Budget";
    public const string BudgetKind = "BUDGET_VERSION";
    public const string BudgetSnapshotSchema = "budget.version-approval/1.0";
    internal const string BudgetWithdrawalOwner = "Main Finance Budget Withdrawal";
    public const string BudgetDecisionRoute = "/internal/finance-budget/approval-results/v2";
    public const string BudgetApplicationRoute = "/internal/finance-budget/approval-application-streams/";
    public const string GlOwner = "Finance GL";
    public const string GlBizType = "FinJournalPost";
    public const string GlJournalKind = "GL_JOURNAL_POST";
    public const string GlReversalKind = "GL_REVERSAL_POST";
    public const string GlSnapshotSchema = "gl.journal-approval/1.0";
    internal const string GlWithdrawalOwner = "Finance GL Withdrawal";
    public const string GlDecisionRoute = "/internal/finance-gl/approval-results/v2";
    public const string GlApplicationRoute = "/internal/finance-gl/approval-application-streams/";
    public string Owner {get;}
    private readonly string glKind;
    internal bool Accepts(ApprovalSubjectV2 subject) => subject.BusinessOwner == Owner
        && subject.BizType == BizType && (Owner == AssetOwner ? subject.SubjectKind is AssetCategoryKind or AssetCardKind : Owner == GlOwner ? IsGlKind(subject.SubjectKind) : subject.SubjectKind == SubjectKind);
    internal static bool IsGlKind(string value) => value is GlJournalKind or GlReversalKind;
    internal string ReceiptAction(ApprovalSubjectV2 subject) => Owner == GlOwner ? subject.SubjectKind : ApplicationAction;
    public string BizType=>Owner==QuoteOwner?QuoteBizType:Owner==AssetOwner?AssetBizType:Owner==BudgetOwner?BudgetBizType:Owner==GlOwner?GlBizType:Owner==ToolOwner?"WMS_TOOL_DISCARD":Owner==DocumentOwner?"PLM_DOCUMENT_REVIEW":Owner==IterationOwner?"PLM_ITER_REVIEW":Owner==LocationRuleOwner?"WMS_LOCATION_RULE_REVIEW":"PLM_REQUIREMENT_SET_REVIEW";
    public string SubjectKind=>Owner==QuoteOwner?QuoteKind:Owner==AssetOwner?glKind:Owner==BudgetOwner?BudgetKind:Owner==GlOwner?glKind:Owner==ToolOwner?"TOOL_DISPOSITION_REQUEST":Owner==DocumentOwner?"DOCUMENT_REVISION":Owner==IterationOwner?"PLM_ITER_REVIEW":Owner==LocationRuleOwner?"LOCATION_RULE_PROPOSAL":"REQUIREMENT_SET_REVISION";
    public string DecisionRoute=>Owner==QuoteOwner?"/internal/erp/quote-review-results/v1":Owner==AssetOwner?AssetDecisionRoute:Owner==BudgetOwner?BudgetDecisionRoute:Owner==GlOwner?GlDecisionRoute:Owner==ToolOwner?"/internal/wms/approval-results/v2":Owner==DocumentOwner?"/internal/plm/document-review-results/v1":Owner==IterationOwner?"/internal/plm/iteration-review-results/v1":Owner==LocationRuleOwner?"/internal/wms/location-rule-review-results/v1":"/internal/plm/requirement-set-review-results/v1";
    public string ApplicationRoute=>Owner==QuoteOwner?"/internal/erp/quote-review-application-streams/v1/":Owner==AssetOwner?AssetApplicationRoute:Owner==BudgetOwner?BudgetApplicationRoute:Owner==GlOwner?GlApplicationRoute:Owner==ToolOwner?"/internal/wms/approval-application-streams/":Owner==DocumentOwner?"/internal/plm/document-review-application-streams/v1/":Owner==IterationOwner?"/internal/plm/iteration-review-application-streams/v1/":Owner==LocationRuleOwner?"/internal/wms/location-rule-review-binding-streams/v1/":"/internal/plm/requirement-set-review-application-streams/v1/";
    internal string ApplicationUnit(ApprovalSubjectV2 subject)=>Owner==GlOwner?subject.SubjectKind:Owner==IterationOwner?ApplicationAction:subject.SubjectId;
    internal string ApplicationAction=>Owner==IterationOwner?Plm.IterationReviewApplicationStoreV1.Action:BizType;
    private ApprovalBusinessProfileV2(string owner, string glKind = GlJournalKind)
    {
        Owner = owner;
        this.glKind = glKind;
    }
    internal static ApprovalBusinessProfileV2 ForGlSubmission(string kind) => IsGlKind(kind)
        ? new(GlOwner, kind) : throw new ArgumentOutOfRangeException(nameof(kind));
    public static ApprovalBusinessProfileV2 For(string owner)=>owner is QuoteOwner or ToolOwner or DocumentOwner or RequirementSetOwner or IterationOwner or LocationRuleOwner or GlOwner or BudgetOwner or AssetOwner
        ?new(owner, owner == AssetOwner ? AssetCategoryKind : GlJournalKind):throw new ScopeAuthorizationExceptionV1("BUSINESS_EVIDENCE_OWNER_UNAVAILABLE",422);
    internal string SubmissionText(string sql)=>Owner==QuoteOwner?throw QuoteJournalOnly():Owner==ToolOwner?sql:sql.Replace("cp6_tool_approval_v1",Owner==AssetOwner?"cp6_asset_approval_v1":Owner==BudgetOwner?"cp6_budget_approval_v1":Owner==GlOwner?"cp6_gl_approval_v1":Owner==DocumentOwner?"cp6_document_review_v1":Owner==IterationOwner?"cp6_iteration_review_v1":Owner==LocationRuleOwner?"cp6_location_rule_review_v1":"cp6_requirement_set_review_v1",StringComparison.Ordinal)
        .Replace("'WMS_TOOL_DISCARD'","'"+BizType+"'",StringComparison.Ordinal).Replace("'TOOL_DISPOSITION_REQUEST'","'"+SubjectKind+"'",StringComparison.Ordinal)
        .Replace("/* GL_SUBJECT_KIND */", Owner is GlOwner or AssetOwner ? "AND o.subject_kind='" + glKind + "'" : "", StringComparison.Ordinal);
    internal FormattableString SubmissionSql(FormattableString sql)=>FormattableStringFactory.Create(SubmissionText(sql.Format),sql.GetArguments());
    internal string FactText(string sql)=>Owner==QuoteOwner?throw QuoteJournalOnly():Owner==ToolOwner?sql:sql.Replace("cp6_tool_approval_fact_v2",Owner==AssetOwner?"cp6_asset_approval_fact_v1":Owner==BudgetOwner?"cp6_budget_approval_fact_v1":Owner==GlOwner?"cp6_gl_approval_fact_v1":Owner==DocumentOwner?"cp6_document_review_fact_v1":Owner==IterationOwner?"cp6_iteration_review_fact_v1":Owner==LocationRuleOwner?"cp6_location_rule_review_fact_v1":"cp6_requirement_set_review_fact_v1",StringComparison.Ordinal)
        .Replace("cp6_tool_application_v2",Owner==AssetOwner?"cp6_asset_approval_application_v1":Owner==BudgetOwner?"cp6_budget_approval_application_v1":Owner==GlOwner?"cp6_gl_approval_application_v1":Owner==DocumentOwner?"cp6_document_review_application_v1":Owner==IterationOwner?"cp6_iteration_review_application_v1":Owner==LocationRuleOwner?"cp6_location_rule_review_application_v1":"cp6_requirement_set_review_application_v1",StringComparison.Ordinal);
    internal FormattableString FactSql(FormattableString sql)=>FormattableStringFactory.Create(FactText(sql.Format),sql.GetArguments());
    private static ScopeAuthorizationExceptionV1 QuoteJournalOnly() => new("QUOTE_JOURNAL_PARTICIPANT_REQUIRED", 422);
    internal Task FenceSubmission(CP6Context db,Guid environment,CancellationToken ct)=>Owner==QuoteOwner?throw QuoteJournalOnly():Owner==ToolOwner
        ?new ToolDispositionApprovalStoreV1(db,environment).Fence(false,ct)
        :Owner==AssetOwner?Task.CompletedTask:Owner==BudgetOwner?Task.CompletedTask:Owner==GlOwner?Task.CompletedTask:Owner==DocumentOwner?new ControlledDocumentReviewStoreV1(db,environment).Fence(false,ct):Owner==IterationOwner?new IterationReviewStoreV1(db,environment).Fence(false,ct):Owner==LocationRuleOwner?new LocationRuleReviewStoreV1(db,environment).Fence(false,ct):new RequirementSetReviewStoreV1(db,environment).Fence(false,ct);
}
