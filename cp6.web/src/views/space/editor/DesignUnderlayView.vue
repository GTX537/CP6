<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import { isAxiosError } from 'axios'
import { designLeaseApi, type SpaceEditLease } from '@/api/space/designLease'
import { designCadParseApi } from '@/api/space/designCadParse'
import { designProjectApi, sameSpaceId, spaceId, versionReadOnlyReason } from '@/api/space/designProject'
import {
  designCodingApi,
  masterApi,
  type LocationCodingEnvelope,
} from '@/api/space/designCoding'
import { AUTH_EVENT, identityStamp } from '@/auth/identity'
import { checkCoding, checkMaster, expectedCoding, useMasterCommand, type MasterRequest } from '@/modules/space-design/coding/masterCommand'
import SpaceMasterReview from '@/modules/space-design/coding/SpaceMasterReview.vue'
import type { IApplySpaceElementCommandBatchResponse, IApplySpaceLayoutCommandBatchResponse, IApplySpaceLocationCodesResponse } from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'
import {
  designElementsApi,
  type EditorCommandEnvelope,
  type ElementPropertiesPayload,
} from '@/api/space/designElements'
import {
  designLayoutApi,
  type LayoutCommandEnvelope,
  type LayoutCommandInput,
} from '@/api/space/designLayout'
import {
  designModelingTemplateApi,
  standardSpaceModelingTemplateFileName,
} from '@/api/space/designModelingTemplate'
import { designUnderlayApi } from '@/api/space/designUnderlay'
import { designExcelCadMatchApi } from '@/api/space/designExcelCadMatch'
import {
  ElementCanvasLayer,
  type CanvasObjectRef,
  type CanvasSelectionMode,
} from '@/modules/space-design/canvas2d/ElementCanvasLayer'
import {
  buildElementCanvasPlan,
  type ElementCanvasDrawable,
} from '@/modules/space-design/canvas2d/elementCanvasPlan'
import {
  SavedCommandHistory,
  buildAlignmentBatch,
  buildDeleteBatch,
  buildDistributionBatch,
  buildRotationBatch,
  buildTranslationBatch,
  isExcelCadHistoryEntry,
  isUnderlayHistoryEntry,
  type AlignmentMode,
  type DistributionMode,
  type EditorCommandInput,
  type EditorHistoryEntry,
  type EditorObjectSnapshot,
  type GenerateRackArrayPayload,
  type ReversibleCommandBatch,
} from '@/modules/space-design/commands/editorBatchCommands'
import { buildCadApplyHistoryEntry } from '@/modules/space-design/commands/cadApplyHistory'
import { buildExcelCadApplyHistoryEntry } from '@/modules/space-design/commands/excelCadApplyHistory'
import { buildUnderlayHistoryEntry } from '@/modules/space-design/commands/underlayHistory'
import {
  buildElementMergePlan,
  type ElementMergePlan,
} from '@/modules/space-design/commands/elementMerge'
import {
  buildElementSplitPlan,
  type ElementSplitPlan,
} from '@/modules/space-design/commands/elementSplit'
import {
  buildElementRedrawPlan,
  maximumElementRedrawVertices,
  validateElementRedrawTarget,
  type ElementRedrawPoint,
} from '@/modules/space-design/commands/elementRedraw'
import {
  buildObjectCopyPlan,
  inspectObjectCopySelection,
  type ObjectCopySource,
} from '@/modules/space-design/commands/objectCopy'
import {
  buildSpaceStudioComponentCreationPlan,
  type SpaceStudioComponentPresetId,
} from '@/modules/space-design/components/staticComponentCatalog'
import DesignBatchToolsPanel from '@/modules/space-design/panels/DesignBatchToolsPanel.vue'
import { sceneElementPropertiesPayload } from '@/modules/space-design/panels/elementProperties'
import DesignLocationCodingPanel from '@/modules/space-design/coding/DesignLocationCodingPanel.vue'
import DesignElementPropertiesPanel from '@/modules/space-design/panels/DesignElementPropertiesPanel.vue'
import DesignWmsAdoptionPanel from '@/modules/space-design/panels/DesignWmsAdoptionPanel.vue'
import SpaceStudioContextPanel from '@/modules/space-design/panels/SpaceStudioContextPanel.vue'
import SpaceStudioChecklist from '@/modules/space-design/panels/SpaceStudioChecklist.vue'
import DesignLayoutCreatePanel from '@/modules/space-design/layout/DesignLayoutCreatePanel.vue'
import DesignLayoutPropertiesPanel from '@/modules/space-design/layout/DesignLayoutPropertiesPanel.vue'
import DesignWarehouseTemplatePanel from '@/modules/space-design/templates/DesignWarehouseTemplatePanel.vue'
import { uploadReuseNotice } from '@/modules/space-design/sources/uploadReuseNotice'
import type {
  LayoutCreateIntent,
  LayoutParentOption,
} from '@/modules/space-design/layout/layoutCreate'
import DesignScenePreview3D from '@/modules/space-design/preview3d/DesignScenePreview3D.vue'
import type { DesignPreviewViewState } from '@/modules/space-design/preview3d/DesignScenePreview3D'
import {
  parseSpaceStudioFloorViewState,
  spaceStudioFloorViewStorageKey,
  type SpaceStudioFloorViewState,
  type SpaceStudioProjectionMode,
} from '@/modules/space-design/preview3d/floorViewState'
import { CadIssueOverlayLayer } from '@/modules/space-design/cad-review/CadIssueOverlayLayer'
import { ElementRedrawOverlayLayer } from '@/modules/space-design/canvas2d/ElementRedrawOverlayLayer'
import DesignCadIssuePanel from '@/modules/space-design/cad-review/DesignCadIssuePanel.vue'
import DesignCadReviewCandidatePicker from '@/modules/space-design/cad-review/DesignCadReviewCandidatePicker.vue'
import DesignExcelCadMatchPanel from '@/modules/space-design/cad-review/DesignExcelCadMatchPanel.vue'
import DesignCadStartWizard from '@/modules/space-design/cad-start/DesignCadStartWizard.vue'
import DesignExcelCadStartWizard from '@/modules/space-design/excel-cad/DesignExcelCadStartWizard.vue'
import {
  cadReviewFreshness,
  parseCadReviewWorkspace,
  resolveCadReviewCanvasObject,
  type CadReviewItem,
  type CadReviewWorkspace,
} from '@/modules/space-design/cad-review/cadReviewWorkspace'
import DesignAiProposalReviewPanel from '@/modules/space-design/ai-review/DesignAiProposalReviewPanel.vue'
import DesignAiProposalDecisionPanel from '@/modules/space-design/ai-review/DesignAiProposalDecisionPanel.vue'
import DesignAiGenerationLauncherPanel from '@/modules/space-design/ai-review/DesignAiGenerationLauncherPanel.vue'
import {
  aiReviewFreshness,
  parseAiProposalReviewWorkspace,
  type AiProposalReviewWorkspace,
  type AiReviewItem,
} from '@/modules/space-design/ai-review/aiProposalReviewWorkspace'
import {
  decodeUnderlay,
  releaseDecodedUnderlay,
} from '@/space-editor/underlay/decodeUnderlay'
import { sourceTypeForUnderlay } from '@/space-editor/underlay/underlayFile'
import {
  calculateUnderlayCalibration,
  deriveSecondCalibrationWorldPoint,
  type UnderlayCalibrationInput,
  type UnderlayCalibrationPreview,
  type UnderlayPixelPoint,
} from '@/space-editor/underlay/underlayCalibration'
import {
  UnderlayStage,
  type UnderlayLayerState,
} from '@/space-editor/underlay/UnderlayStage'
import { screenToWorld, type ViewState } from '@/space-editor/coords'
import type {
  ISpaceDesignSceneDto,
  ISpaceDraftWarehouseTemplatePreviewDto,
  ISpaceExcelCadRackMatchV1,
  ISpaceExcelCadApplyDto,
  ISpaceSceneElementDto,
  ISpaceSceneElementAttributeDto,
  ISpaceSceneFloorDto,
  ISpaceSceneAisleDto,
  ISpaceSceneRackDto,
  ISpaceSceneRackLevelDto,
  ISpaceSceneZoneDto,
  ISpaceUpdateLayoutAisleDto,
  ISpaceUpdateLayoutRackDto,
  ISpaceUpdateLayoutZoneDto,
  ISpaceWarehouseTemplateDto,
  ISpaceWarehouseTemplateInstantiationPreviewDto,
  IPreviewSpaceLocationCodesResponse,
} from '../../../../../sdk/typescript/space-design-v1/spaceDesignV1Client'

const maxUploadBytes = 100 * 1024 * 1024
const maxCadReviewArtifactBytes = 20 * 1024 * 1024
const maxAiReviewArtifactBytes = 50 * 1024 * 1024
const pollAttempts = 30
const pollDelayMs = 2000
const inspectorTabs = ['properties', 'batch', 'issues'] as const
type InspectorTab = typeof inspectorTabs[number]
const defaultCanvasViewport: Pick<ViewState, 'panX' | 'panY' | 'zoom'> = {
  panX: 0,
  panY: 0,
  zoom: 0.05,
}

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const versionId = computed(() => String(route.params.versionId ?? ''))
const floorLogicalId = computed(() => String(route.params.floorLogicalId ?? ''))
const generationRunId = computed(() => String(route.query.generationRunId ?? ''))
const matchJobId = computed(() => String(route.query.matchJobId ?? ''))
const cadSourceId = computed(() => String(route.query.cadSourceId ?? ''))
const cadParseJobId = computed(() => String(route.query.cadParseJobId ?? ''))
const excelSourceId = computed(() => String(route.query.excelSourceId ?? ''))
const excelPreflightJobId = computed(
  () => String(route.query.excelPreflightJobId ?? ''),
)
const initialFloorViewState = readFloorViewState(
  versionId.value,
  floorLogicalId.value,
)
const canvasRef = ref<HTMLDivElement>()
const fileInputRef = ref<HTMLInputElement>()
const cadFileInputRef = ref<HTMLInputElement>()
const cadReviewFileInputRef = ref<HTMLInputElement>()
const aiReviewFileInputRef = ref<HTMLInputElement>()
const designScene = ref<ISpaceDesignSceneDto | null>(null)
const floor = ref<ISpaceSceneFloorDto | null>(null)
const selectedObjects = ref<CanvasObjectRef[]>([])
const cadReviewWorkspace = ref<CadReviewWorkspace | null>(null)
const cadWizardVisible = ref(false)
const cadCandidatePickerVisible = ref(false)
const excelCadWizardVisible = ref(Boolean(
  excelSourceId.value && excelPreflightJobId.value && !matchJobId.value,
))
const cadReviewPanelVisible = ref(false)
const matchPanelVisible = ref(Boolean(matchJobId.value))
const activeCadReviewItemId = ref('')
const aiReviewWorkspace = ref<AiProposalReviewWorkspace | null>(null)
const aiReviewPanelVisible = ref(false)
const aiDecisionPanelVisible = ref(false)
const aiGenerationPanelVisible = ref(false)
const aiGenerationSourceId = ref('')
const inspectorTab = ref<InspectorTab>('properties')
const sourceListRefreshKey = ref(0)
const activeAiReviewItemId = ref('')
const loading = ref(true)
const projectionMode = ref<SpaceStudioProjectionMode>(
  initialFloorViewState?.projectionMode ?? '2d',
)
const uploading = ref(false)
const downloadingTemplate = ref(false)
const savingCalibration = ref(false)
const savingElement = ref(false)
const warehouseTemplates = ref<ISpaceWarehouseTemplateDto[]>([])
const warehouseTemplatePreview = ref<ISpaceWarehouseTemplateInstantiationPreviewDto | null>(null)
const warehouseTemplateLoading = ref(false)
const warehouseTemplateApplying = ref(false)
const warehouseTemplateError = ref('')
const draftTemplatePreview = ref<ISpaceDraftWarehouseTemplatePreviewDto | null>(null)
const draftTemplateCreating = ref(false)
const draftTemplateError = ref('')
const pendingWarehouseTemplateApply = ref<{
  templateId: string
  templateFloorKey: string
  request: {
    schemaVersion: number
    siteId: string
    templateVersionId: string
    proposalHash: string
    templateFloorKey: string
    commandBatchId: string
    clientInstanceId: string
    leaseId: string
    expectedFloorRevision: number
    expectedContentRevision: number
  }
} | null>(null)
const calibrationMode = ref(false)
const statusText = ref('')
const saveState = ref<'idle' | 'saving' | 'saved' | 'failed'>('idle')
const lastSavedAt = ref<Date | null>(null)
const unsavedEnvelope = ref<EditorCommandEnvelope | LayoutCommandEnvelope | null>(null)
const unsavedCodingEnvelope = ref<LocationCodingEnvelope | null>(null)
const locationCodingPreview = ref<IPreviewSpaceLocationCodesResponse | null>(null)
const locationCodingBusy = ref(false)
const revisionConflict = ref(false)
const master = useMasterCommand(versionId, floorLogicalId, masterApi)
const pendingMaster = master.pending
const comparisonInput = master.comparison
const recoveryNotice = master.notice
const recoveryReason = master.reason
const needsLookup = computed(() => pendingMaster.value?.phase === 'UNKNOWN' || pendingMaster.value?.phase === 'UNREGISTERED')
class MasterStopped extends Error {}
const masterReview = ref<InstanceType<typeof SpaceMasterReview>>()
const previousCoding = ref<IPreviewSpaceLocationCodesResponse | null>(null)
let sceneRequest = 0
let editorGeneration = 0
function resetMasterView() {
  editorGeneration++
  sceneRequest++
  masterReview.value?.close()
  unsavedEnvelope.value = null
  unsavedCodingEnvelope.value = null
  previousCoding.value = null
  locationCodingPreview.value = null
  locationCodingBusy.value = false
  saveState.value = 'idle'
  revisionConflict.value = false
}
function restoreCommand() {
  const record = pendingMaster.value
  if (!record) return
  if ('mode' in record.body) unsavedCodingEnvelope.value = record.body
  else unsavedEnvelope.value = record.body.elements ?? record.body.layout
  saveState.value = 'failed'
  revisionConflict.value = true
}
function resetVersionView() {
  resetMasterView()
  cancelElementRedraw(false)
  warehouseTemplatePreview.value = null
  draftTemplatePreview.value = null
  warehouseTemplateLoading.value = false
  warehouseTemplateApplying.value = false
  draftTemplateCreating.value = false
  warehouseTemplateError.value = draftTemplateError.value = ''
  savingElement.value = false
  lastSavedAt.value = null
  selectedObjects.value = []
  history.clear()
  touchHistory()
  cadReviewWorkspace.value = null
  aiReviewWorkspace.value = null
  activeCadReviewItemId.value = activeAiReviewItemId.value = ''
  statusText.value = ''
  elementLayer?.setScene(null)
  stage?.setContent(null, null)
  cadIssueOverlay?.clear()
  designScene.value = null
  floor.value = null
}
function identityChanged() {
  invalidateLease()
  resetVersionView()
  warehouseTemplates.value = []
  pendingWarehouseTemplateApply.value = null
  if (!disposed) {
    void loadScene(true)
    void loadWarehouseTemplates()
  }
}
// 身份和存档变化时先撤下旧输入，再由当前身份的存档恢复。查回按钮永远不会自动重发。
watch(master.synchronized, () => {
  if (!master.ready.value) {
    resetMasterView()
    return
  }
  restoreCommand()
}, { flush: 'sync' })
watch(master.stale, stale => {
  if (!stale || disposed) return
  master.stale.value = false
  void loadScene()
})
const unsavedCommands = computed(
  () => unsavedEnvelope.value?.commands ?? (unsavedCodingEnvelope.value ? [unsavedCodingEnvelope.value] : []),
)
const unsavedCommandBatchId = computed(
  () => unsavedEnvelope.value?.commandBatchId ?? unsavedCodingEnvelope.value?.commandBatchId,
)
const lease = ref<SpaceEditLease | null>(null)
const checkingVersion = '正在核对版本，暂时只读。'
const compatibilityReason = ref(checkingVersion)
let editRequest = 0
let leaseExpiryTimer: number | undefined
const leaseState = ref<'loading' | 'owned' | 'held' | 'lost' | 'released'>('loading')
const viewportWidth = ref(window.innerWidth)
const parseStatus = ref('')
const parseProgress = ref(0)
const parseStartedAt = ref<Date | null>(null)
const parseElapsed = ref('')
const parseError = ref('')
const canvasZoomPercent = ref(5)
type CanvasTool = 'select' | 'pan' | 'measure' | 'redraw'
const canvasSelectionTool = ref<CanvasTool>('select')
const canvasViewport = ref({
  ...(initialFloorViewState?.canvasViewport ?? defaultCanvasViewport),
})
const preview3dViewState = ref<DesignPreviewViewState | null>(
  initialFloorViewState?.preview3d ?? null,
)
const pointerCoordinates = ref('X — / Y —')
const canvasPointerWorld = ref<{ x: number; y: number } | null>(null)
const measurementText = ref('')
const measurementStart = ref<{ x: number; y: number } | null>(null)
const redrawSession = ref<{
  targetLogicalId: string
  points: ElementRedrawPoint[]
} | null>(null)
const redrawHover = ref<ElementRedrawPoint | null>(null)
let panGesture: {
  screenX: number
  screenY: number
  viewport: Pick<ViewState, 'panX' | 'panY' | 'zoom'>
} | null = null
let leaseRenewTimer: number | null = null
let parseElapsedTimer: number | null = null
let floorViewPersistenceTimer: number | null = null
let pendingFloorViewState: {
  storageKey: string
  state: SpaceStudioFloorViewState
} | null = null
const visible = ref(initialFloorViewState?.underlay?.visible ?? true)
const opacity = ref(initialFloorViewState?.underlay?.opacityPercent ?? 55)
const locked = ref(initialFloorViewState?.underlay?.locked ?? true)
const calibrationPoints = ref([
  { pixel: null as UnderlayPixelPoint | null },
  { pixel: null as UnderlayPixelPoint | null },
  { pixel: null as UnderlayPixelPoint | null },
])
const calibrationSettings = ref({
  distanceMillimeters: 10_000,
  originX: 0,
  originY: 0,
  rotationZ: 0,
  validationWorldX: 0,
  validationWorldY: 10_000,
})
let stage: UnderlayStage | null = null
let elementLayer: ElementCanvasLayer | null = null
let cadIssueOverlay: CadIssueOverlayLayer | null = null
let elementRedrawOverlay: ElementRedrawOverlayLayer | null = null
let resizeObserver: ResizeObserver | null = null
let disposed = false
const clientInstanceId = tabClientInstanceId()
const history = new SavedCommandHistory()
const historyRevision = ref(0)

const calibrated = computed(() => Boolean(floor.value?.underlayCalibrationId))
const hasUnderlay = computed(() => Boolean(floor.value?.underlaySourceId))
const narrowReadonly = computed(() => viewportWidth.value < 1280)
const editBlocked = computed(
  () =>
    !!compatibilityReason.value ||
    loading.value ||
    designScene.value?.versionStatus !== 'Draft' ||
    !master.ready.value ||
    narrowReadonly.value ||
    leaseState.value !== 'owned',
)
const readonlyScene = computed(() => editBlocked.value || revisionConflict.value)
const leaseLabel = computed(() => {
  if (narrowReadonly.value) return '窄屏只读'
  if (compatibilityReason.value) return t(compatibilityReason.value)
  if (leaseState.value === 'owned') return `租约至 ${formatTime(lease.value?.expiresAtUtc)}`
  if (leaseState.value === 'held') {
    return `由 ${lease.value?.holderDisplayName ?? lease.value?.ownerUserId ?? '其他编辑者'} 编辑至 ${formatTime(lease.value?.expiresAtUtc)}`
  }
  if (leaseState.value === 'lost') return '租约已丢失 · 未同步命令已保留'
  return '正在确认编辑租约'
})
const saveLabel = computed(() => {
  if (saveState.value === 'saving') return `保存中 · ${unsavedCommands.value.length} 条`
  if (saveState.value === 'failed') return `保存失败 · ${unsavedCommands.value.length} 条未同步`
  if (redrawSession.value) return `未保存重画 · ${redrawSession.value.points.length} 个顶点`
  if (lastSavedAt.value) return `已保存 ${lastSavedAt.value.toLocaleTimeString()}`
  return '尚无修改'
})
const redrawStatus = computed(() => redrawSession.value
  ? `重画 ${redrawSession.value.points.length}/${maximumElementRedrawVertices} 点 · Enter 完成 · Backspace 回退 · Esc 取消`
  : '')
const cadReviewWorkspaceFreshness = computed(() => {
  const workspace = cadReviewWorkspace.value
  const scene = designScene.value
  if (!workspace || !scene) return null
  return cadReviewFreshness(workspace, {
    modelVersionId: String(scene.modelVersionId ?? versionId.value),
    floorLogicalId: floorLogicalId.value,
    contentRevision: Number(scene.contentRevision ?? 0),
    contentHash: scene.contentHash,
  })
})
const cadReviewWorkspaceStale = computed(
  () => cadReviewWorkspaceFreshness.value?.fresh === false,
)
const hasCurrentCadForExcel = computed(() => Boolean(
  cadSourceId.value
  && cadParseJobId.value
  && cadReviewWorkspace.value
  && cadReviewWorkspace.value.sourceId === cadSourceId.value
  && cadReviewWorkspace.value.cadParseJobId === cadParseJobId.value
  && !cadReviewWorkspaceStale.value,
))
const aiReviewWorkspaceFreshness = computed(() => {
  const workspace = aiReviewWorkspace.value
  const scene = designScene.value
  if (!workspace || !scene) return null
  return aiReviewFreshness(workspace, {
    modelVersionId: String(scene.modelVersionId ?? versionId.value),
    floorLogicalId: floorLogicalId.value,
    contentRevision: Number(scene.contentRevision ?? 0),
    contentHash: scene.contentHash,
  })
})
const aiReviewWorkspaceStale = computed(
  () => aiReviewWorkspaceFreshness.value?.fresh === false,
)
const activeElements = computed(() =>
  (designScene.value?.elements ?? []).filter(
    (element) => element.revision?.lifecycleState === 'Active',
  ),
)
const activeRacks = computed(() =>
  (designScene.value?.racks ?? []).filter(
    (rack) => rack.revision?.lifecycleState === 'Active',
  ),
)
const activeZones = computed<LayoutParentOption[]>(() =>
  (designScene.value?.zones ?? [])
    .filter((zone) => zone.revision?.lifecycleState === 'Active')
    .flatMap((zone) => zone.revision?.logicalId
      ? [{
          logicalId: zone.revision.logicalId,
          code: zone.zoneCode ?? zone.revision.logicalId,
          name: zone.name,
        }]
      : []),
)
const activeAisles = computed<LayoutParentOption[]>(() =>
  (designScene.value?.aisles ?? [])
    .filter((aisle) => aisle.revision?.lifecycleState === 'Active')
    .flatMap((aisle) => aisle.revision?.logicalId && aisle.zoneLogicalId
      ? [{
          logicalId: aisle.revision.logicalId,
          code: aisle.aisleCode ?? aisle.revision.logicalId,
          name: aisle.name,
          zoneLogicalId: aisle.zoneLogicalId,
        }]
      : []),
)
const selectedElement = computed<ISpaceSceneElementDto | null>(() => {
  const selection = selectedObjects.value
  if (selection.length !== 1 || selection[0]?.ownerKind !== 'Element') {
    return null
  }
  return (
    activeElements.value.find(
      (element) =>
        element.revision?.logicalId === selection[0]?.logicalId,
    ) ?? null
  )
})
const selectedRack = computed<ISpaceSceneRackDto | null>(() => {
  const selection = selectedObjects.value
  if (selection.length !== 1 || selection[0]?.ownerKind !== 'Rack') return null
  return (
    activeRacks.value.find(
      (rack) => rack.revision?.logicalId === selection[0]?.logicalId,
    ) ?? null
  )
})
const selectedZone = computed<ISpaceSceneZoneDto | null>(() => {
  const selection = selectedObjects.value
  if (selection.length !== 1 || selection[0]?.ownerKind !== 'Zone') return null
  return (designScene.value?.zones ?? []).find(
    (zone) => zone.revision?.logicalId === selection[0]?.logicalId &&
      zone.revision?.lifecycleState === 'Active',
  ) ?? null
})
const selectedAisle = computed<ISpaceSceneAisleDto | null>(() => {
  const selection = selectedObjects.value
  if (selection.length !== 1 || selection[0]?.ownerKind !== 'Aisle') return null
  return (designScene.value?.aisles ?? []).find(
    (aisle) => aisle.revision?.logicalId === selection[0]?.logicalId &&
      aisle.revision?.lifecycleState === 'Active',
  ) ?? null
})
const selectedRackLevels = computed<ISpaceSceneRackLevelDto[]>(() => {
  const rackLogicalId = selectedRack.value?.revision?.logicalId
  return rackLogicalId
    ? (designScene.value?.rackLevels ?? []).filter((level) =>
        level.rackLogicalId === rackLogicalId &&
        level.revision?.lifecycleState === 'Active')
    : []
})
const selectedLayoutObject = computed(() =>
  selectedZone.value ?? selectedAisle.value ?? selectedRack.value,
)
const selectedEditorObjectCount = computed(() => selectedObjects.value.filter(
  (selection) => selection.ownerKind === 'Element' || selection.ownerKind === 'Rack',
).length)
const canUndo = computed(() => {
  historyRevision.value
  return history.canUndo
})
const canRedo = computed(() => {
  historyRevision.value
  return history.canRedo
})
const selectionBounds = computed(() => {
  if (selectedEditorObjectCount.value === 0) return ''
  try {
    const bounds = selectedSnapshots().map((snapshot) => snapshot.bounds)
    return `X ${Math.round(Math.min(...bounds.map((item) => item.minX)))}…${Math.round(
      Math.max(...bounds.map((item) => item.maxX)),
    )} / Y ${Math.round(Math.min(...bounds.map((item) => item.minY)))}…${Math.round(
      Math.max(...bounds.map((item) => item.maxY)),
    )} mm`
  } catch {
    return ''
  }
})
const selectedAttributes = computed<ISpaceSceneElementAttributeDto[]>(() => {
  const revisionId = selectedElement.value?.revision?.revisionId
  return revisionId
    ? (designScene.value?.elementAttributes ?? []).filter(
        (attribute) => attribute.elementRevisionId === revisionId,
      )
    : []
})
const elementRedrawEligibility = computed<{ eligible: boolean; reason: string }>(() => {
  if (!selectedElement.value) {
    return { eligible: false, reason: '请选择一个通用元素进行重画' }
  }
  if (readonlyScene.value) {
    return { eligible: false, reason: '当前场景只读，无法重画' }
  }
  if (projectionMode.value !== '2d') {
    return { eligible: false, reason: '请切换到 2D 后重画' }
  }
  if (calibrationMode.value) {
    return { eligible: false, reason: '请先完成或取消底图标定' }
  }
  try {
    validateElementRedrawTarget(selectedElement.value)
    return { eligible: true, reason: '' }
  } catch (error) {
    return {
      eligible: false,
      reason: error instanceof Error ? error.message : '当前对象不能重画',
    }
  }
})
const selectedMergeElements = computed<ISpaceSceneElementDto[]>(() => {
  if (
    selectedObjects.value.length < 2
    || selectedObjects.value.some((selection) => selection.ownerKind !== 'Element')
  ) {
    return []
  }
  const byLogicalId = new Map(
    activeElements.value.flatMap((element) => element.revision?.logicalId
      ? [[element.revision.logicalId, element] as const]
      : []),
  )
  return selectedObjects.value.flatMap((selection) => {
    const element = byLogicalId.get(selection.logicalId)
    return element ? [element] : []
  })
})
const elementMergeState = computed<{
  plan?: ElementMergePlan
  error?: string
}>(() => {
  if (selectedMergeElements.value.length !== selectedObjects.value.length) {
    return { error: '仅支持合并 2–20 个通用元素' }
  }
  try {
    return {
      plan: buildElementMergePlan(
        selectedMergeElements.value,
        designScene.value?.elementAttributes ?? [],
      ),
    }
  } catch (error) {
    return {
      error: error instanceof Error ? error.message : '当前选择不能合并',
    }
  }
})
const objectCopyState = computed<{ eligible: boolean; reason: string }>(() => {
  if (selectedEditorObjectCount.value !== selectedObjects.value.length) {
    return { eligible: false, reason: '仅支持复制通用元素和货架' }
  }
  try {
    return inspectObjectCopySelection(selectedCopySources())
  } catch (error) {
    return {
      eligible: false,
      reason: error instanceof Error ? error.message : '当前选择不能复制',
    }
  }
})
const elementSplitState = computed<{
  plan?: ElementSplitPlan
  error?: string
}>(() => {
  if (!selectedElement.value) {
    return { error: '请选择一个组合元素进行拆分' }
  }
  try {
    return {
      plan: buildElementSplitPlan(
        selectedElement.value,
        designScene.value?.elementAttributes ?? [],
      ),
    }
  } catch (error) {
    return {
      error: error instanceof Error ? error.message : '当前对象不能拆分',
    }
  }
})
const calibrationState = computed<{
  input?: UnderlayCalibrationInput
  preview?: UnderlayCalibrationPreview
  issue: string
}>(() => {
  const size = stage?.getRasterSize()
  const [point1, point2, validationPoint] = calibrationPoints.value
  if (
    !size ||
    !point1?.pixel ||
    !point2?.pixel ||
    !validationPoint?.pixel
  ) {
    return { issue: '请依次选择 P1 原点、P2 比例点和 V 验证点' }
  }
  try {
    const derivedPoint2World = deriveSecondCalibrationWorldPoint({
      point1Pixel: point1.pixel,
      point2Pixel: point2.pixel,
      originWorld: {
        x: calibrationSettings.value.originX,
        y: calibrationSettings.value.originY,
      },
      distanceMillimeters: calibrationSettings.value.distanceMillimeters,
      rotationZ: calibrationSettings.value.rotationZ,
    })
    const point2World = {
      x: Math.round(derivedPoint2World.x),
      y: Math.round(derivedPoint2World.y),
    }
    const input: UnderlayCalibrationInput = {
      pixelWidth: size.width,
      pixelHeight: size.height,
      point1: {
        pixel: point1.pixel,
        world: {
          x: calibrationSettings.value.originX,
          y: calibrationSettings.value.originY,
        },
      },
      point2: {
        pixel: point2.pixel,
        world: point2World,
      },
      validationPoint: {
        pixel: validationPoint.pixel,
        world: {
          x: calibrationSettings.value.validationWorldX,
          y: calibrationSettings.value.validationWorldY,
        },
      },
    }
    return {
      input,
      preview: calculateUnderlayCalibration(input),
      issue: '',
    }
  } catch {
    return { issue: '请检查两点间距、真实距离、旋转和验证点位置' }
  }
})
const calibrationPreview = computed(() => calibrationState.value.preview ?? null)
const calibrationWithinTolerance = computed(() => {
  const preview = calibrationPreview.value
  return Boolean(
    preview &&
      preview.validationErrorMillimeters <= preview.errorThresholdMillimeters,
  )
})

onMounted(async () => {
  window.addEventListener(AUTH_EVENT, identityChanged)
  restoreCommand()
  window.addEventListener('resize', updateViewportWidth)
  window.addEventListener('keydown', onStudioKeydown)
  window.addEventListener('beforeunload', protectPendingDraftWork)
  await nextTick()
  if (!canvasRef.value) return
  stage = new UnderlayStage(canvasRef.value)
  stage.setLayerState({
    visible: visible.value,
    opacity: opacity.value / 100,
    locked: locked.value,
  })
  stage.stage.on('pointermove.space-studio-tools', onCanvasPointerMove)
  stage.stage.on('pointerdown.space-studio-tools', onCanvasPointerDown)
  stage.stage.on('pointerup.space-studio-tools', onCanvasPointerUp)
  stage.stage.on('click.space-studio-tools', onCanvasToolClick)
  stage.stage.on('wheel.space-studio-tools', onCanvasWheel)
  elementLayer = new ElementCanvasLayer(
    stage.stage,
    selectObjects,
    moveCanvasObjects,
  )
  cadIssueOverlay = new CadIssueOverlayLayer(stage.stage)
  elementRedrawOverlay = new ElementRedrawOverlayLayer(stage.stage)
  applyCanvasViewport(canvasViewport.value, false)
  resizeObserver = new ResizeObserver((entries) => {
    const size = entries[0]?.contentRect
    if (size) {
      stage?.resize(size.width, size.height)
      elementLayer?.resize()
      cadIssueOverlay?.resize()
      elementRedrawOverlay?.resize()
    }
  })
  resizeObserver.observe(canvasRef.value)
  const active = viewTicket()
  await loadScene(true)
  if (!active()) return
  void loadWarehouseTemplates()
  if (narrowReadonly.value) {
    projectionMode.value = '3d'
    inspectorTab.value = 'issues'
  }
  if (cadSourceId.value && cadParseJobId.value) {
    void monitorCadParse()
  } else if (cadSourceId.value) {
    cadWizardVisible.value = true
  }
})
const allLocationsCoded = computed(
  () => {
    const active = (designScene.value?.locations ?? []).filter(
      (location) => location.revision?.lifecycleState === 'Active',
    )
    return active.length > 0 && active.every(
      (location) => Boolean(location.locationCode?.trim()),
    )
  },
)
const publishReady = computed(
  () => (!cadReviewWorkspace.value ||
    (!cadReviewWorkspaceStale.value &&
      cadReviewWorkspace.value.summary.openBlockingCount === 0)) &&
    allLocationsCoded.value,
)

onBeforeRouteUpdate(async () => {
  if (pendingWarehouseTemplateApply.value) {
    ElMessage.warning('模板 Apply 状态尚未确认；请先按原幂等请求安全重试，再切换楼层')
    return false
  }
  if (redrawSession.value) {
    try {
      await ElMessageBox.confirm(
        '当前重画仍未确认保存，切换楼层会丢弃这些画布顶点。',
        '未保存重画',
        {
          type: 'warning',
          confirmButtonText: '丢弃并切换',
          cancelButtonText: '留在当前楼层',
        },
      )
      cancelElementRedraw(false)
    } catch {
      return false
    }
  }
  if (!unsavedEnvelope.value && !unsavedCodingEnvelope.value) return true
  try {
    await ElMessageBox.confirm(
      '当前楼层仍有未同步命令。切换前可导出完整命令包，之后在原楼层继续恢复。',
      '未同步命令',
      {
        type: 'warning',
        confirmButtonText: '导出并切换',
        cancelButtonText: '留在当前楼层',
      },
    )
    exportRecoveryDraft()
    return true
  } catch {
    return false
  }
})

onBeforeUnmount(() => {
  window.removeEventListener(AUTH_EVENT, identityChanged)
  flushPendingFloorViewState()
  disposed = true
  window.removeEventListener('resize', updateViewportWidth)
  window.removeEventListener('keydown', onStudioKeydown)
  window.removeEventListener('beforeunload', protectPendingDraftWork)
  stopLeaseRenewal()
  if (parseElapsedTimer !== null) window.clearInterval(parseElapsedTimer)
  const leaseId = lease.value?.leaseId
  if (leaseId && leaseState.value === 'owned') {
    void designLeaseApi.release(
      versionId.value,
      floorLogicalId.value,
      leaseId,
      clientInstanceId,
    )
  }
  resizeObserver?.disconnect()
  elementLayer?.destroy()
  elementLayer = null
  cadIssueOverlay?.destroy()
  cadIssueOverlay = null
  elementRedrawOverlay?.destroy()
  elementRedrawOverlay = null
  stage?.destroy()
  stage = null
})

watch(narrowReadonly, (isNarrow, wasNarrow) => {
  if (isNarrow) {
    projectionMode.value = '3d'
    inspectorTab.value = 'issues'
    invalidateLease(versionId.value, floorLogicalId.value)
  } else if (wasNarrow) {
    void loadScene(true)
  }
}, { flush: 'sync' })

watch(readonlyScene, (isReadonly) => {
  elementLayer?.setEnabled(!isReadonly && canvasSelectionTool.value === 'select')
  if (isReadonly && redrawSession.value && compatibilityReason.value !== checkingVersion) cancelElementRedraw(false)
})

watch([visible, opacity, locked], () => {
  const state: Partial<UnderlayLayerState> = {
    visible: visible.value,
    opacity: opacity.value / 100,
    locked: locked.value,
  }
  stage?.setLayerState(state)
  scheduleFloorViewStatePersistence()
})

watch(matchJobId, (jobId) => {
  if (jobId) {
    excelCadWizardVisible.value = false
    openMatchPanel()
    return
  }

  closeMatchPanel()
}, { immediate: true })

watch(
  [versionId, floorLogicalId],
  ([nextVersion, nextFloor], [previousVersion, previousFloor]) => {
    if (nextVersion === previousVersion && nextFloor === previousFloor) return
    flushPendingFloorViewState()
    invalidateLease(previousVersion, previousFloor)
    resetVersionView()
    restoreCommand()
    restoreFloorViewState(nextVersion, nextFloor)
    void loadScene(true)
    if (!warehouseTemplates.value.length) void loadWarehouseTemplates()
  },
  { flush: 'sync' },
)

async function loadScene(acquire = false): Promise<void> {
  const sequence = ++sceneRequest
  editRequest++
  compatibilityReason.value = checkingVersion
  const stamp = identityStamp()
  const scope = master.scope()
  const current = () => !disposed && sequence === sceneRequest && stamp === identityStamp() &&
    scope.version === master.scope().version && scope.floor === master.scope().floor
  loading.value = true
  try {
    const scene = await designUnderlayApi.getScene(
      versionId.value,
      floorLogicalId.value,
    )
    if (!current()) return
    if (!scene.floor || !sameSpaceId(scene.modelVersionId, scope.version) ||
        !sameSpaceId(scene.floor.revision?.logicalId, scope.floor) ||
        !Number.isSafeInteger(scene.floor.revisionNumber) || !Number.isSafeInteger(scene.contentRevision))
      throw new Error('返回的楼层或版本与当前设计不一致')
    designScene.value = scene
    floor.value = scene.floor
    if (locationCodingPreview.value &&
      (locationCodingPreview.value.baseFloorRevision !== (scene.floor.revisionNumber ?? 0) ||
       locationCodingPreview.value.baseContentRevision !== (scene.contentRevision ?? 0))) {
      previousCoding.value = locationCodingPreview.value
      locationCodingPreview.value = null
    }
    elementLayer?.setScene(scene)
    const activeIds = new Set([
      ...(scene.elements ?? [])
        .filter(
          (element) => element.revision?.lifecycleState === 'Active',
        )
        .map((element) => element.revision?.logicalId),
      ...(scene.racks ?? [])
        .filter((rack) => rack.revision?.lifecycleState === 'Active')
        .map((rack) => rack.revision?.logicalId),
    ])
    selectedObjects.value = selectedObjects.value.filter((selection) =>
      activeIds.has(selection.logicalId),
    )
    elementLayer?.setSelected(
      selectedObjects.value.map((selection) => selection.logicalId),
    )
    statusText.value = scene.floor.underlaySourceId
      ? calibrated.value
        ? t('底图已加载并标定')
        : t('底图已加载，等待两点标定')
      : t('尚未上传底图')
    if (scene.floor.underlaySourceId) {
      await loadContent(scene.floor.underlaySourceId, current)
    } else {
      stage?.setContent(null, scene.floor)
    }
    if (!current()) return
    if (cadReviewWorkspaceStale.value) {
      activeCadReviewItemId.value = ''
      cadIssueOverlay?.clear()
    }
    if (aiReviewWorkspaceStale.value) {
      activeAiReviewItemId.value = ''
      cadIssueOverlay?.clear()
    }
    await checkEditAccess(acquire === true ? 'acquire' : 'refresh')
  } catch {
    if (current()) {
      invalidateLease(versionId.value, floorLogicalId.value)
      compatibilityReason.value = '只读：场景加载失败，请重新加载。'
      ElMessage.error(t('底图场景加载失败'))
    }
  } finally {
    if (current()) loading.value = false
  }
}

async function loadWarehouseTemplates(): Promise<void> {
  const active = viewTicket()
  warehouseTemplateLoading.value = true
  warehouseTemplateError.value = ''
  try {
    const templates = await designProjectApi.getWarehouseTemplates()
    if (active()) warehouseTemplates.value = templates
  } catch {
    if (!active()) return
    warehouseTemplates.value = []
    warehouseTemplateError.value = '整仓模板目录暂不可用；手工构件仍可继续。'
  } finally {
    if (active()) warehouseTemplateLoading.value = false
  }
}

async function previewWarehouseTemplate(
  template: ISpaceWarehouseTemplateDto,
): Promise<void> {
  const active = viewTicket()
  if (readonlyScene.value || warehouseTemplateLoading.value || warehouseTemplateApplying.value ||
    savingElement.value) return
  warehouseTemplateLoading.value = true
  warehouseTemplateError.value = ''
  try {
    const preview = await designProjectApi.previewWarehouseTemplate(
      template.id,
      template.latestVersion.id,
    )
    if (!active() || readonlyScene.value) return
    warehouseTemplatePreview.value = preview
    pendingWarehouseTemplateApply.value = null
    ElMessage.success('模板预览已密封；确认前 Draft 保持不变')
  } catch {
    if (!active()) return
    warehouseTemplatePreview.value = null
    warehouseTemplateError.value = '模板预览失败，请重新加载目录后再试。'
  } finally {
    if (active()) warehouseTemplateLoading.value = false
  }
}

async function previewDraftWarehouseTemplate(): Promise<void> {
  const active = viewTicket()
  const contentRevision = designScene.value?.contentRevision
  if (readonlyScene.value || warehouseTemplateApplying.value ||
    draftTemplateCreating.value || contentRevision === undefined) return
  draftTemplateCreating.value = true
  draftTemplateError.value = ''
  try {
    const preview = await designProjectApi.previewTenantWarehouseTemplateFromDraft(versionId.value, contentRevision)
    if (!active() || readonlyScene.value || contentRevision !== designScene.value?.contentRevision) return
    draftTemplatePreview.value = preview
    ElMessage.success('当前 Draft 已通过可复用模板检查；确认创建前仍为零写入')
  } catch (error) {
    if (!active()) return
    draftTemplatePreview.value = null
    draftTemplateError.value = isAxiosError(error)
      ? String(error.response?.data?.detail ?? error.message)
      : '当前 Draft 还不能制作为租户模板。'
  } finally {
    if (active()) draftTemplateCreating.value = false
  }
}

async function createDraftWarehouseTemplate(payload: {
  templateCode: string
  name: string
  description?: string
}): Promise<void> {
  const active = viewTicket()
  const preview = draftTemplatePreview.value
  const contentRevision = designScene.value?.contentRevision
  if (!preview || contentRevision === undefined ||
    readonlyScene.value || draftTemplateCreating.value) return
  if (preview.contentRevision !== contentRevision) {
    draftTemplatePreview.value = null
    draftTemplateError.value = 'Draft 已变化，请重新检查并密封模板预览。'
    return
  }
  try {
    await ElMessageBox.confirm(
      `将当前 ${preview.counts?.floors ?? 0} 层、` +
        `${preview.counts?.racks ?? 0} 货架的布局保存为租户私有模板。` +
        '模板版本创建后不可修改，是否继续？',
      '确认创建租户模板',
      {
        type: 'warning',
        confirmButtonText: '确认创建',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  if (!active() || readonlyScene.value || contentRevision !== designScene.value?.contentRevision) return
  draftTemplateCreating.value = true
  draftTemplateError.value = ''
  try {
    const created = await designProjectApi.createTenantWarehouseTemplateFromDraft(
      versionId.value,
      {
        ...payload,
        expectedContentRevision: contentRevision,
        proposalHash: preview.proposalHash,
      },
    )
    if (!active()) return
    draftTemplatePreview.value = null
    await loadWarehouseTemplates()
    if (!active()) return
    ElMessage.success(`租户模板“${created.template.name}”已创建并加入目录`)
  } catch (error) {
    if (!active()) return
    const code = isAxiosError(error) ? error.response?.data?.code : undefined
    if (code === 'SPACE_WAREHOUSE_TEMPLATE_PROPOSAL_STALE' ||
      code === 'SPACE_CONCURRENCY_CONFLICT') {
      draftTemplatePreview.value = null
    }
    draftTemplateError.value = isAxiosError(error)
      ? String(error.response?.data?.detail ?? error.message)
      : '租户模板创建失败。'
  } finally {
    if (active()) draftTemplateCreating.value = false
  }
}

async function applyWarehouseTemplateFloor(payload: {
  templateId: string
  templateFloorKey: string
}): Promise<void> {
  const active = viewTicket()
  const scene = designScene.value
  const currentFloor = floor.value
  const currentLeaseId = lease.value?.leaseId
  const preview = warehouseTemplatePreview.value
  if (!scene || !currentFloor || !currentLeaseId || !preview ||
    readonlyScene.value || warehouseTemplateApplying.value || savingElement.value) return

  const pending = pendingWarehouseTemplateApply.value
  const canRetryPending = pending?.templateId === payload.templateId &&
    pending.templateFloorKey === payload.templateFloorKey
  if (pending && !canRetryPending) {
    warehouseTemplateError.value =
      '已有状态未确认的模板命令包；请先按原模板楼层安全重试。'
    return
  }
  let request = canRetryPending ? pending.request : null
  if (request && (!await checkEditAccess('refresh') || readonlyScene.value || scene !== designScene.value)) return
  if (!request) {
    const templateFloor = preview.floors.find(
      (item) => item.key === payload.templateFloorKey,
    )
    if (!templateFloor || preview.templateId !== payload.templateId) {
      warehouseTemplateError.value = '模板预览与所选楼层不一致，请重新预览。'
      return
    }
    const racks = preview.racks.filter(
      (item) => item.floorKey === payload.templateFloorKey,
    )
    const locationCount = racks.reduce(
      (total, rack) => total + rack.columns * rack.levels * rack.depths,
      0,
    )
    try {
      await ElMessageBox.confirm(
        `将模板 ${templateFloor.floorCode} 原子写入当前楼层，预计新增 ` +
          `${racks.length} 个货架和 ${locationCount} 个库位。` +
          '操作仅修改当前 Draft，不直接修改 Published/WMS。是否继续？',
        '确认整仓模板写入',
        {
          type: 'warning',
          confirmButtonText: '确认写入 Draft',
          cancelButtonText: '取消',
        },
      )
    } catch {
      return
    }
    if (readonlyScene.value || scene !== designScene.value || currentLeaseId !== lease.value?.leaseId) return
    const siteId = String(scene.siteId ?? '')
    if (!siteId) {
      warehouseTemplateError.value = '当前场景缺少 Site 身份，无法安全写入模板。'
      return
    }
    request = {
      schemaVersion: 1,
      siteId,
      templateVersionId: preview.templateVersionId,
      proposalHash: preview.proposalHash,
      templateFloorKey: payload.templateFloorKey,
      commandBatchId: crypto.randomUUID(),
      clientInstanceId,
      leaseId: currentLeaseId,
      expectedFloorRevision: currentFloor.revisionNumber ?? 0,
      expectedContentRevision: scene.contentRevision ?? 0,
    }
    pendingWarehouseTemplateApply.value = {
      ...payload,
      request,
    }
  }

  if (!sameSpaceId(request.leaseId, currentLeaseId)) {
    warehouseTemplateError.value = '租约已变化，请保留原请求并核对模板写入结果。'
    return
  }
  warehouseTemplateApplying.value = true
  savingElement.value = true
  saveState.value = 'saving'
  warehouseTemplateError.value = ''
  try {
    const response = await designProjectApi.applyWarehouseTemplateFloor(
      versionId.value,
      floorLogicalId.value,
      payload.templateId,
      request,
    )
    if (!active()) return
    pendingWarehouseTemplateApply.value = null
    saveState.value = 'saved'
    lastSavedAt.value = new Date()
    await loadScene()
    if (!active()) return
    ElMessage.success(
      `模板楼层已原子写入：${response.appliedCounts.racks} 个货架、` +
        `${response.appliedCounts.locations} 个库位` +
        (response.idempotentReplay ? '（幂等重放）' : ''),
    )
  } catch (error) {
    if (!active()) return
    saveState.value = 'failed'
    const code = isAxiosError(error) ? error.response?.data?.code : undefined
    if (code === 'SPACE_EDIT_LEASE_LOST') {
      loseEditLease()
      warehouseTemplateError.value = '编辑租约已丢失；模板未部分写入。'
    } else if (code === 'SPACE_WAREHOUSE_TEMPLATE_PROPOSAL_STALE') {
      pendingWarehouseTemplateApply.value = null
      warehouseTemplatePreview.value = null
      warehouseTemplateError.value = '模板 Proposal 已过期且零写入，请重新生成预览。'
    } else if (
      code === 'SPACE_FLOOR_REVISION_CONFLICT' ||
      code === 'SPACE_VERSION_CONFLICT'
    ) {
      pendingWarehouseTemplateApply.value = null
      revisionConflict.value = true
      warehouseTemplateError.value = 'Draft 已变化且零写入；请刷新场景并重新确认模板。'
    } else {
      warehouseTemplateError.value =
        '模板 Apply 状态未确认；原命令包已保留，可按原幂等请求安全重试。'
    }
  } finally {
    if (active()) {
      warehouseTemplateApplying.value = false
      savingElement.value = false
    }
  }
}

function chooseCadReviewArtifact(): void {
  cadReviewFileInputRef.value?.click()
}

function chooseCadFile(): void {
  cadFileInputRef.value?.click()
}

function openExistingCadCatalog(): void {
  cadCandidatePickerVisible.value = true
}

async function selectExistingCadReview(
  sourceId: string,
  jobId: string,
): Promise<void> {
  const {
    cadSourceId: _oldCadSource,
    cadParseJobId: _oldCadJob,
    excelSourceId: _oldExcelSource,
    excelPreflightJobId: _oldPreflight,
    matchJobId: _oldMatch,
    ...remainingQuery
  } = route.query
  cadCandidatePickerVisible.value = false
  cadReviewWorkspace.value = null
  cadReviewPanelVisible.value = false
  excelCadWizardVisible.value = false
  matchPanelVisible.value = false
  parseError.value = ''
  stopParseElapsed()
  await router.replace({
    query: {
      ...remainingQuery,
      cadSourceId: sourceId,
      cadParseJobId: jobId,
    },
  })
  void monitorCadParse()
}

async function reparseExistingCad(sourceId: string): Promise<void> {
  const {
    cadSourceId: _oldCadSource,
    cadParseJobId: _oldCadJob,
    excelSourceId: _oldExcelSource,
    excelPreflightJobId: _oldPreflight,
    matchJobId: _oldMatch,
    ...remainingQuery
  } = route.query
  cadCandidatePickerVisible.value = false
  cadReviewWorkspace.value = null
  cadReviewPanelVisible.value = false
  excelCadWizardVisible.value = false
  matchPanelVisible.value = false
  parseStatus.value = ''
  parseProgress.value = 0
  parseError.value = ''
  stopParseElapsed()
  await router.replace({
    query: { ...remainingQuery, cadSourceId: sourceId },
  })
  cadWizardVisible.value = true
  ElMessage.info('历史结果不会直接写入 Draft；请重新确认坐标、映射与当前 Revision。')
}

function openExcelCadWorkflow(): void {
  if (!hasCurrentCadForExcel.value) {
    ElMessage.warning('请先完成并加载当前楼层的 CAD 审核，再上传 Excel。')
    return
  }
  excelCadWizardVisible.value = true
}

function onExcelSourceUploaded(): void {
  sourceListRefreshKey.value += 1
}

async function onExcelPreflightStarted(
  sourceId: string,
  jobId: string,
): Promise<void> {
  await router.replace({
    query: {
      ...route.query,
      excelSourceId: sourceId,
      excelPreflightJobId: jobId,
    },
  })
}

async function onExcelCadMatchStarted(jobId: string): Promise<void> {
  await router.replace({
    query: {
      ...route.query,
      matchJobId: jobId,
    },
  })
  excelCadWizardVisible.value = false
  openMatchPanel()
  ElMessage.success('Excel–CAD 权威匹配已启动；确认 Apply 前 Draft 保持不变。')
}

async function onCadFileSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || readonlyScene.value) return
  const active = viewTicket()
  if (file.size > maxUploadBytes) {
    ElMessage.error('CAD 文件不能超过 100MB')
    return
  }
  uploading.value = true
  try {
    const uploaded = await designCadParseApi.upload(versionId.value, file)
    if (!active() || readonlyScene.value) return
    sourceListRefreshKey.value += 1
    parseStatus.value = uploaded.source.state
    await router.replace({
      query: {
        ...route.query,
        cadSourceId: uploaded.source.id,
      },
    })
    cadWizardVisible.value = true
    const reuseNotice = uploadReuseNotice('CAD', uploaded.reused)
    if (reuseNotice) {
      ElMessage.info(reuseNotice)
    } else {
      ElMessage.success('CAD 已上传。安全扫描完成后可按冻结映射启动解析。')
    }
  } catch {
    ElMessage.error('CAD 上传失败，当前 Draft 未变更')
  } finally {
    uploading.value = false
  }
}

async function onCadParseStarted(jobId: string): Promise<void> {
  cadWizardVisible.value = false
  parseStartedAt.value = new Date()
  parseStatus.value = 'Queued'
  parseProgress.value = 0
  parseError.value = ''
  await router.replace({
    query: { ...route.query, cadParseJobId: jobId },
  })
  ElMessage.success('CAD 解析已启动；当前 Draft 仍可继续编辑。')
  void monitorCadParse()
}

async function onCadReviewArtifactSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  if (file.size > maxCadReviewArtifactBytes) {
    ElMessage.error('CAD 问题工件不能超过 20MB')
    return
  }
  try {
    const workspace = parseCadReviewWorkspace(await file.text())
    cadReviewWorkspace.value = workspace
    cadReviewPanelVisible.value = true
    matchPanelVisible.value = false
    aiReviewPanelVisible.value = false
    aiDecisionPanelVisible.value = false
    aiGenerationPanelVisible.value = false
    activeCadReviewItemId.value = ''
    activeAiReviewItemId.value = ''
    cadIssueOverlay?.clear()
    await nextTick()
    if (cadReviewWorkspaceStale.value) {
      ElMessage.warning('CAD 问题工件与当前模型修订不一致，已禁用定位')
    } else {
      ElMessage.success(`已加载 ${workspace.summary.totalCount} 条 CAD 审查项`)
    }
  } catch {
    ElMessage.error('CAD 问题工件无效或已损坏')
  }
}

function focusCadReviewItem(item: CadReviewItem): void {
  if (cadReviewWorkspaceStale.value) {
    ElMessage.warning('CAD 问题工件已过期，请重新生成后定位')
    return
  }
  activeCadReviewItemId.value = item.reviewItemId
  if (projectionMode.value === '3d' && !narrowReadonly.value) {
    setProjectionMode('2d')
  }

  const object = resolveCadReviewCanvasObject(
    item,
    activeRacks.value,
    activeElements.value,
  )
  selectObjects(object ? [object] : [], 'replace')
  const viewport = narrowReadonly.value ? null : viewportForCadReviewItem(item)
  if (viewport) applyCanvasViewport(viewport)
  if (!narrowReadonly.value && !cadIssueOverlay?.focus(item)) {
    ElMessage.warning('该问题没有可用的画布范围')
  }
}

function focusNextCadReviewItem(): void {
  inspectorTab.value = 'issues'
  const workspace = cadReviewWorkspace.value
  if (!workspace || cadReviewWorkspaceStale.value) {
    ElMessage.info(
      workspace
        ? 'CAD 问题工件已过期，请重新生成后定位'
        : '当前没有已加载的 CAD 问题工件',
    )
    return
  }
  cadReviewPanelVisible.value = true
  const severityOrder: Record<CadReviewItem['severity'], number> = {
    Blocking: 0,
    Warning: 1,
    Info: 2,
  }
  const candidates = workspace.items
    .filter((item) => item.status === 'Open' && item.location.canFocusCanvas)
    .sort((left, right) =>
      severityOrder[left.severity] - severityOrder[right.severity]
      || left.reviewItemId.localeCompare(right.reviewItemId))
  if (candidates.length === 0) {
    ElMessage.info('当前没有可定位的 Open CAD 问题')
    return
  }
  const currentIndex = candidates.findIndex(
    (item) => item.reviewItemId === activeCadReviewItemId.value,
  )
  focusCadReviewItem(candidates[(currentIndex + 1) % candidates.length]!)
}

function viewportForCadReviewItem(
  item: CadReviewItem,
): Pick<ViewState, 'panX' | 'panY' | 'zoom'> | null {
  const canvasStage = stage?.stage
  const bounds = item.location.bounds
  const anchor = item.location.anchor
  if (!item.location.canFocusCanvas || !canvasStage || (!bounds && !anchor)) {
    return null
  }
  const centerX = anchor?.x ?? ((bounds?.minX ?? 0) + (bounds?.maxX ?? 0)) / 2
  const centerY = anchor?.y ?? ((bounds?.minY ?? 0) + (bounds?.maxY ?? 0)) / 2
  const rawWidth = bounds ? bounds.maxX - bounds.minX : 0
  const rawHeight = bounds ? bounds.maxY - bounds.minY : 0
  const padding = item.location.suggestedPaddingMillimeters * 2
  const hasArea = rawWidth > 0 || rawHeight > 0
  const zoom = hasArea
    ? Math.min(
        0.2,
        Math.max(
          0.01,
          Math.min(
            (canvasStage.width() - 100) / Math.max(1, rawWidth + padding),
            (canvasStage.height() - 100) / Math.max(1, rawHeight + padding),
          ),
        ),
      )
    : defaultCanvasViewport.zoom
  return {
    zoom,
    panX: centerX - canvasStage.width() / (2 * zoom),
    panY: centerY - canvasStage.height() / (2 * zoom),
  }
}

function applyCanvasViewport(
  viewport: Pick<ViewState, 'panX' | 'panY' | 'zoom'>,
  persist = true,
): void {
  canvasViewport.value = { ...viewport }
  canvasZoomPercent.value = Math.round(viewport.zoom * 100)
  stage?.setViewport(viewport)
  elementLayer?.setViewport(viewport)
  cadIssueOverlay?.setViewport(viewport)
  elementRedrawOverlay?.setViewport(viewport)
  if (persist) scheduleFloorViewStatePersistence()
}

function resetCanvasViewport(): void {
  applyCanvasViewport(defaultCanvasViewport)
}

function setProjectionMode(mode: SpaceStudioProjectionMode): void {
  projectionMode.value = narrowReadonly.value && mode === '2d' ? '3d' : mode
  scheduleFloorViewStatePersistence()
}

function onPreview3dViewStateChange(state: DesignPreviewViewState): void {
  preview3dViewState.value = state
  scheduleFloorViewStatePersistence()
}

function restoreFloorViewState(nextVersionId: string, nextFloorLogicalId: string): void {
  const stored = readFloorViewState(nextVersionId, nextFloorLogicalId)
  projectionMode.value = narrowReadonly.value
    ? '3d'
    : stored?.projectionMode ?? '2d'
  preview3dViewState.value = stored?.preview3d ?? null
  visible.value = stored?.underlay?.visible ?? true
  opacity.value = stored?.underlay?.opacityPercent ?? 55
  locked.value = stored?.underlay?.locked ?? true
  applyCanvasViewport(stored?.canvasViewport ?? defaultCanvasViewport, false)
}

function scheduleFloorViewStatePersistence(): void {
  const currentVersionId = versionId.value
  const currentFloorLogicalId = floorLogicalId.value
  if (!currentVersionId || !currentFloorLogicalId) return
  pendingFloorViewState = {
    storageKey: spaceStudioFloorViewStorageKey(
      currentVersionId,
      currentFloorLogicalId,
    ),
    state: {
      schemaVersion: 1,
      projectionMode: projectionMode.value,
      canvasViewport: { ...canvasViewport.value },
      ...(preview3dViewState.value
        ? { preview3d: preview3dViewState.value }
        : {}),
      underlay: {
        visible: visible.value,
        opacityPercent: opacity.value,
        locked: locked.value,
      },
    },
  }
  if (floorViewPersistenceTimer !== null) return
  floorViewPersistenceTimer = window.setTimeout(
    flushPendingFloorViewState,
    120,
  )
}

function flushPendingFloorViewState(): void {
  if (floorViewPersistenceTimer !== null) {
    window.clearTimeout(floorViewPersistenceTimer)
    floorViewPersistenceTimer = null
  }
  const pending = pendingFloorViewState
  pendingFloorViewState = null
  if (!pending) return
  try {
    window.sessionStorage.setItem(
      pending.storageKey,
      JSON.stringify(pending.state),
    )
  } catch {
    // Private browsing or a full storage quota must not block model editing.
  }
}

function readFloorViewState(
  currentVersionId: string,
  currentFloorLogicalId: string,
): SpaceStudioFloorViewState | null {
  if (typeof window === 'undefined' || !currentVersionId || !currentFloorLogicalId) {
    return null
  }
  try {
    return parseSpaceStudioFloorViewState(
      window.sessionStorage.getItem(
        spaceStudioFloorViewStorageKey(currentVersionId, currentFloorLogicalId),
      ),
    )
  } catch {
    return null
  }
}

function canvasWorldPoint(): { x: number; y: number } | null {
  const canvasStage = stage?.stage
  const point = canvasStage?.getPointerPosition()
  if (!canvasStage || !point) return null
  return screenToWorld(point, {
    ...canvasViewport.value,
    height: canvasStage.height(),
  })
}

function selectCanvasTool(tool: Exclude<CanvasTool, 'redraw'>): void {
  if (redrawSession.value) cancelElementRedraw(false)
  canvasSelectionTool.value = tool
  elementLayer?.setEnabled(tool === 'select' && !readonlyScene.value)
  if (tool === 'measure') {
    measurementStart.value = null
    measurementText.value = '测量：请选择起点'
  }
}

function onCanvasPointerMove(): void {
  const canvasStage = stage?.stage
  const screen = canvasStage?.getPointerPosition()
  const world = canvasWorldPoint()
  canvasPointerWorld.value = world
  if (world) pointerCoordinates.value = `X ${Math.round(world.x)} / Y ${Math.round(world.y)} mm`
  if (canvasSelectionTool.value === 'redraw') {
    redrawHover.value = world
      ? { x: Math.round(world.x), y: Math.round(world.y) }
      : null
    elementRedrawOverlay?.setDraft(
      redrawSession.value?.points ?? [],
      redrawHover.value,
    )
    return
  }
  if (!canvasStage || !screen || !panGesture || canvasSelectionTool.value !== 'pan') return
  applyCanvasViewport({
    zoom: panGesture.viewport.zoom,
    panX: panGesture.viewport.panX - (screen.x - panGesture.screenX) / panGesture.viewport.zoom,
    panY: panGesture.viewport.panY + (screen.y - panGesture.screenY) / panGesture.viewport.zoom,
  })
}

function onCanvasPointerDown(): void {
  const point = stage?.stage.getPointerPosition()
  if (canvasSelectionTool.value !== 'pan' || !point) return
  panGesture = {
    screenX: point.x,
    screenY: point.y,
    viewport: { ...canvasViewport.value },
  }
}

function onCanvasPointerUp(): void {
  panGesture = null
}

function onCanvasToolClick(): void {
  if (canvasSelectionTool.value === 'redraw') {
    const session = redrawSession.value
    const world = canvasWorldPoint()
    if (!session || !world) return
    if (session.points.length >= maximumElementRedrawVertices) {
      ElMessage.warning(`重画最多支持 ${maximumElementRedrawVertices} 个顶点`)
      return
    }
    const point = { x: Math.round(world.x), y: Math.round(world.y) }
    if (session.points.some((candidate) =>
      candidate.x === point.x && candidate.y === point.y)) {
      ElMessage.warning('重画顶点不能重复')
      return
    }
    redrawSession.value = {
      ...session,
      points: [...session.points, point],
    }
    elementRedrawOverlay?.setDraft(redrawSession.value.points, redrawHover.value)
    return
  }
  if (canvasSelectionTool.value !== 'measure') return
  const world = canvasWorldPoint()
  if (!world) return
  if (!measurementStart.value) {
    measurementStart.value = world
    measurementText.value = '测量：请选择终点'
    return
  }
  const distance = Math.hypot(
    world.x - measurementStart.value.x,
    world.y - measurementStart.value.y,
  )
  measurementText.value = `测量 ${distance.toFixed(1)} mm`
  measurementStart.value = null
}

function startElementRedraw(): void {
  const element = selectedElement.value
  if (!element || !elementRedrawEligibility.value.eligible) {
    ElMessage.warning(elementRedrawEligibility.value.reason)
    return
  }
  const logicalId = element.revision?.logicalId
  if (!logicalId) return
  measurementStart.value = null
  measurementText.value = ''
  redrawSession.value = { targetLogicalId: logicalId, points: [] }
  redrawHover.value = null
  canvasSelectionTool.value = 'redraw'
  elementLayer?.setEnabled(false)
  elementRedrawOverlay?.setDraft([], null)
  ElMessage.info('请依次点击多边形顶点；Enter 完成，Esc 取消')
}

function removeLastRedrawPoint(): void {
  const session = redrawSession.value
  if (!session || session.points.length === 0) return
  redrawSession.value = {
    ...session,
    points: session.points.slice(0, -1),
  }
  elementRedrawOverlay?.setDraft(redrawSession.value.points, redrawHover.value)
}

function cancelElementRedraw(announce = true): void {
  const hadSession = Boolean(redrawSession.value)
  redrawSession.value = null
  redrawHover.value = null
  elementRedrawOverlay?.clear()
  canvasSelectionTool.value = 'select'
  elementLayer?.setEnabled(!readonlyScene.value)
  if (announce && hadSession) ElMessage.info('已取消重画，Draft 未发生写入')
}

async function completeElementRedraw(): Promise<void> {
  const session = redrawSession.value
  if (!session || savingElement.value || readonlyScene.value) return
  const element = activeElements.value.find(
    (candidate) => candidate.revision?.logicalId === session.targetLogicalId,
  )
  if (!element) {
    ElMessage.error('重画目标已失效，请刷新场景后重试')
    cancelElementRedraw(false)
    return
  }
  const revisionId = element.revision?.revisionId
  const attributes = revisionId
    ? (designScene.value?.elementAttributes ?? []).filter(
        (attribute) => attribute.elementRevisionId === revisionId,
      )
    : []
  let plan
  try {
    plan = buildElementRedrawPlan(element, attributes, session.points)
  } catch (error) {
    ElMessage.warning(error instanceof Error ? error.message : '重画几何无效')
    return
  }
  try {
    await ElMessageBox.confirm(
      `将 ${plan.vertexCount} 个顶点保存为多边形，并保留对象 LogicalId ${plan.logicalId}、业务属性及 CAD 来源。确认前 Draft 尚未写入，保存后可撤销。`,
      '确认重画',
      {
        type: 'warning',
        confirmButtonText: '确认保存',
        cancelButtonText: '继续绘制',
      },
    )
  } catch {
    return
  }
  const saved = await runBatchTool('重画异常对象', plan.batch)
  if (!saved) return
  cancelElementRedraw(false)
  selectObjects([{ logicalId: plan.logicalId, ownerKind: 'Element' }], 'replace')
}

function onCanvasWheel(event: { evt: WheelEvent }): void {
  event.evt.preventDefault()
  const direction = event.evt.deltaY > 0 ? 0.9 : 1.1
  const zoom = Math.min(1, Math.max(0.001, canvasViewport.value.zoom * direction))
  applyCanvasViewport({ ...canvasViewport.value, zoom })
}

function closeCadReviewPanel(): void {
  cadReviewPanelVisible.value = false
  activeCadReviewItemId.value = ''
  cadIssueOverlay?.clear()
}

function openMatchPanel(): void {
  if (!matchJobId.value) return
  inspectorTab.value = 'issues'
  matchPanelVisible.value = true
  cadReviewPanelVisible.value = false
  aiReviewPanelVisible.value = false
  aiDecisionPanelVisible.value = false
  aiGenerationPanelVisible.value = false
  activeCadReviewItemId.value = ''
  activeAiReviewItemId.value = ''
  cadIssueOverlay?.clear()
}

function closeMatchPanel(): void {
  matchPanelVisible.value = false
  cadIssueOverlay?.clear()
}

function focusExcelCadMatchRow(row: ISpaceExcelCadRackMatchV1): void {
  if (projectionMode.value === '3d') setProjectionMode('2d')
  const item = excelCadMatchAsReviewItem(row)
  const object = resolveCadReviewCanvasObject(
    item,
    activeRacks.value,
    activeElements.value,
  )
  selectObjects(object ? [object] : [], 'replace')
  const viewport = viewportForCadReviewItem(item)
  if (viewport) applyCanvasViewport(viewport)
  cadIssueOverlay?.focus(item)
}

function excelCadMatchAsReviewItem(
  row: ISpaceExcelCadRackMatchV1,
): CadReviewItem {
  const disposition = String(row.disposition ?? 'Unmatched')
  const severity: CadReviewItem['severity'] =
    disposition === 'Conflict' || disposition === 'Error'
      ? 'Blocking'
      : disposition === 'Unmatched' ? 'Warning' : 'Info'
  const location = row.location
  const rawBounds = location?.bounds
  const bounds = rawBounds
    && rawBounds.minX !== undefined
    && rawBounds.minY !== undefined
    && rawBounds.maxX !== undefined
    && rawBounds.maxY !== undefined
    ? {
        minX: rawBounds.minX,
        minY: rawBounds.minY,
        maxX: rawBounds.maxX,
        maxY: rawBounds.maxY,
      }
    : undefined
  const rawAnchor = location?.anchor
  const anchor = rawAnchor
    && rawAnchor.x !== undefined
    && rawAnchor.y !== undefined
    ? { x: rawAnchor.x, y: rawAnchor.y, z: rawAnchor.z ?? 0 }
    : undefined
  return {
    reviewItemId: row.excelRowId ?? `excel-row-${row.rowNumber ?? 0}`,
    trackingKey: row.excelRowId ?? `excel-row-${row.rowNumber ?? 0}`,
    kind: disposition === 'Conflict'
      ? 'ExcelConflict'
      : disposition === 'Error' ? 'ExcelError' : 'ExcelUnmatched',
    severity,
    status: 'Open',
    code: `SPACE_EXCEL_CAD_${disposition.toUpperCase()}`,
    relatedCodes: row.errorCodes ?? [],
    suggestedActionCode: 'review-authoritative-match',
    sourceRef: row.matchedSourceRef,
    previewObjectId: row.cadPreviewObjectId,
    targetLogicalId: row.editorLogicalId,
    rackCode: row.values?.rackCode,
    confidenceBand: row.cadConfidenceBand,
    location: {
      kind: location?.kind ?? 'Document',
      floorLogicalId: location?.floorLogicalId ?? floorLogicalId.value,
      layerId: location?.layerId,
      blockName: location?.blockName,
      sourceRef: location?.sourceRef,
      previewObjectId: location?.previewObjectId,
      bounds,
      anchor,
      suggestedPaddingMillimeters:
        location?.suggestedPaddingMillimeters ?? 0,
      canFocusCanvas: location?.canFocusCanvas ?? false,
    },
    upstreamEvidenceSha256: row.matchEvidenceSha256 ?? '0'.repeat(64),
  }
}

function chooseAiReviewArtifact(): void {
  aiReviewFileInputRef.value?.click()
}

async function onAiReviewArtifactSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file) return
  if (file.size > maxAiReviewArtifactBytes) {
    ElMessage.error('AI 提案审查工件不能超过 50MB')
    return
  }
  try {
    const workspace = parseAiProposalReviewWorkspace(await file.text())
    aiReviewWorkspace.value = workspace
    aiReviewPanelVisible.value = true
    matchPanelVisible.value = false
    aiDecisionPanelVisible.value = false
    aiGenerationPanelVisible.value = false
    cadReviewPanelVisible.value = false
    activeAiReviewItemId.value = ''
    activeCadReviewItemId.value = ''
    cadIssueOverlay?.clear()
    await nextTick()
    if (aiReviewWorkspaceStale.value) {
      ElMessage.warning('AI 提案基线与当前模型修订不一致，已禁用定位和圈选')
    } else {
      ElMessage.success(`已加载 ${workspace.summary.totalCount} 条 AI 仓库提案`)
    }
  } catch {
    ElMessage.error('AI 提案审查工件无效或已损坏')
  }
}

function focusAiReviewItem(item: AiReviewItem): void {
  if (aiReviewWorkspaceStale.value) {
    ElMessage.warning('AI 提案基线已过期，请重新生成后定位')
    return
  }
  activeAiReviewItemId.value = item.reviewItemId
  if (projectionMode.value === '3d') setProjectionMode('2d')
  const overlayItem = aiReviewAsCadReviewItem(item)
  const object = resolveCadReviewCanvasObject(
    overlayItem,
    activeRacks.value,
    activeElements.value,
  )
  selectObjects(object ? [object] : [], 'replace')
  const viewport = viewportForCadReviewItem(overlayItem)
  if (viewport) applyCanvasViewport(viewport)
  if (!cadIssueOverlay?.focus(overlayItem)) {
    ElMessage.warning('该提案没有可用的规则几何范围')
  }
}

function aiReviewAsCadReviewItem(item: AiReviewItem): CadReviewItem {
  const severity: CadReviewItem['severity'] = item.hasBlockingIssue
    ? 'Blocking'
    : item.readiness === 'NeedsReview' ? 'Warning' : 'Info'
  return {
    reviewItemId: item.reviewItemId,
    trackingKey: item.sourceKey,
    kind: 'LowConfidenceProposal',
    severity,
    status: 'Open',
    code: `AI_${item.objectType.toUpperCase()}_${item.difference.kind.toUpperCase()}`,
    relatedCodes: item.issues.map(issue => issue.code),
    suggestedActionCode: 'review-ai-proposal',
    sourceRef: item.sourceRef,
    targetLogicalId: item.logicalId,
    confidenceBand: item.confidenceBand === 'Medium'
      ? 'Review'
      : item.confidenceBand,
    location: {
      kind: 'Entity',
      floorLogicalId: item.location.floorLogicalId,
      sourceRef: item.location.sourceRef,
      bounds: item.location.bounds,
      anchor: item.location.anchor,
      suggestedPaddingMillimeters: item.location.suggestedPaddingMillimeters,
      canFocusCanvas: item.location.canFocusCanvas,
    },
    upstreamEvidenceSha256: aiReviewWorkspace.value?.proposalSetSha256
      ?? '0'.repeat(64),
  }
}

function closeAiReviewPanel(): void {
  aiReviewPanelVisible.value = false
  activeAiReviewItemId.value = ''
  cadIssueOverlay?.clear()
}

function openAiDecisionPanel(): void {
  if (!generationRunId.value) {
    ElMessage.warning('请从生成任务携带 generationRunId 进入编辑器')
    return
  }
  aiDecisionPanelVisible.value = true
  aiGenerationPanelVisible.value = false
  matchPanelVisible.value = false
  aiReviewPanelVisible.value = false
  cadReviewPanelVisible.value = false
  activeAiReviewItemId.value = ''
  activeCadReviewItemId.value = ''
  cadIssueOverlay?.clear()
}

function openAiGenerationPanel(): void {
  aiGenerationSourceId.value = ''
  aiGenerationPanelVisible.value = true
  aiDecisionPanelVisible.value = false
  matchPanelVisible.value = false
  aiReviewPanelVisible.value = false
  cadReviewPanelVisible.value = false
  activeAiReviewItemId.value = ''
  activeCadReviewItemId.value = ''
  cadIssueOverlay?.clear()
}

function closeAiGenerationPanel(): void {
  aiGenerationPanelVisible.value = false
  aiGenerationSourceId.value = ''
}

function closeAiDecisionPanel(): void {
  aiDecisionPanelVisible.value = false
}

function onAiReviewCompleted(): void {
  ElMessage.success('本次 AI 提案审查已全部完成，可以进入 Apply 阶段')
}

async function onAiProposalsApplied(): Promise<void> {
  await loadScene()
}

async function onAiRunRecovered(runId: string): Promise<void> {
  await router.replace({
    query: {
      ...route.query,
      generationRunId: runId,
    },
  })
  aiDecisionPanelVisible.value = true
}

async function onAiRunCreated(runId: string): Promise<void> {
  aiGenerationPanelVisible.value = false
  await router.replace({
    query: {
      ...route.query,
      generationRunId: runId,
    },
  })
  aiDecisionPanelVisible.value = true
}

function chooseFile(): void {
  fileInputRef.value?.click()
}

async function downloadStandardExcelTemplate(): Promise<void> {
  if (downloadingTemplate.value) return
  downloadingTemplate.value = true
  let objectUrl: string | null = null
  try {
    const content = await designModelingTemplateApi.downloadStandardExcel()
    objectUrl = URL.createObjectURL(content)
    const link = document.createElement('a')
    link.href = objectUrl
    link.download = standardSpaceModelingTemplateFileName
    link.click()
    ElMessage.success('标准建模 Excel 模板已下载')
  } catch {
    ElMessage.error('标准建模 Excel 模板下载失败')
  } finally {
    if (objectUrl) URL.revokeObjectURL(objectUrl)
    downloadingTemplate.value = false
  }
}

async function onFileSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  input.value = ''
  if (!file || uploading.value || readonlyScene.value) return
  const active = viewTicket()
  const originalLease = lease.value?.leaseId
  const current = () => active() && !readonlyScene.value && sameSpaceId(originalLease, lease.value?.leaseId)
  if (file.size > maxUploadBytes) {
    ElMessage.error(t('底图文件不能超过 100MB'))
    return
  }

  let sourceType
  try {
    sourceType = sourceTypeForUnderlay(file)
  } catch {
    ElMessage.error(t('只支持 PDF、PNG、JPG 底图'))
    return
  }

  uploading.value = true
  statusText.value = t('正在安全上传底图')
  try {
    const result = await designUnderlayApi.upload(
      versionId.value,
      file,
      sourceType,
    )
    if (!current()) return
    const fileId = result.file?.id
    const sourceId = result.source?.id
    if (!fileId || !sourceId) {
      throw new Error('Underlay upload response is incomplete')
    }
    sourceListRefreshKey.value += 1
    const reuseNotice = uploadReuseNotice('底图', result.reused)
    if (reuseNotice) ElMessage.info(reuseNotice)

    if (result.file?.state === 'Clean') {
      await attachAndRender(sourceId)
    } else if (result.file?.state === 'Rejected') {
      throw new Error(result.file.scanResultCode || 'Underlay rejected')
    } else {
      statusText.value = t('文件已隔离，等待安全扫描')
      await waitForClean(fileId, sourceId, current)
    }
  } catch {
    statusText.value = t('底图上传或扫描失败')
    ElMessage.error(t('底图上传或扫描失败'))
  } finally {
    uploading.value = false
  }
}

async function waitForClean(fileId: string, sourceId: string, current: () => boolean): Promise<void> {
  for (let attempt = 0; attempt < pollAttempts && !disposed; attempt++) {
    await delay(pollDelayMs)
    if (!current()) return
    const file = await designUnderlayApi.getFile(versionId.value, fileId)
    if (!current()) return
    if (file.state === 'Clean') {
      await attachAndRender(sourceId)
      return
    }
    if (file.state === 'Rejected' || file.state === 'Deleted') {
      throw new Error(file.scanResultCode || `Underlay state ${file.state}`)
    }
  }
  if (!disposed) {
    statusText.value = t('安全扫描仍在进行，请稍后刷新')
    ElMessage.warning(t('安全扫描仍在进行，请稍后刷新'))
  }
}

async function attachAndRender(sourceId: string): Promise<void> {
  if (readonlyScene.value) return
  const current = floor.value
  const currentScene = designScene.value
  const activeLeaseId = lease.value?.leaseId
  if (!current
    || currentScene?.contentRevision === undefined
    || !activeLeaseId
    || leaseState.value !== 'owned') {
    throw new Error('An active edit lease and current scene are required')
  }
  const replacing = Boolean(current.underlaySourceId)
  const commandBatchId = crypto.randomUUID()
  const response = await designUnderlayApi.attach(
    versionId.value,
    floorLogicalId.value,
    {
      sourceId,
      expectedFloorRevision: current.revisionNumber ?? 0,
      expectedContentRevision: currentScene.contentRevision,
      clientInstanceId,
      leaseId: activeLeaseId,
      commandBatchId,
    },
    `underlay-attach:${commandBatchId}`,
  )
  if (!response.floor || !response.history) {
    throw new Error('Attach response is missing its floor or history')
  }
  const entry = buildUnderlayHistoryEntry(
    response.history,
    replacing ? '替换底图' : '挂接底图',
  )
  history.push(entry)
  touchHistory()
  floor.value = response.floor
  sourceListRefreshKey.value += 1
  visible.value = true
  locked.value = false
  cancelCalibration()
  await loadScene()
  statusText.value = calibrated.value
    ? t('底图已加载并标定')
    : t('底图已加载，等待两点标定')
  ElMessage.success(t('底图已安全加载'))
}

async function removeUnderlay(): Promise<void> {
  if (readonlyScene.value) return
  const current = floor.value
  const currentScene = designScene.value
  const activeLeaseId = lease.value?.leaseId
  if (!current?.underlaySourceId
    || currentScene?.contentRevision === undefined
    || !activeLeaseId
    || leaseState.value !== 'owned') return
  try {
    await ElMessageBox.confirm(
      t('移除当前底图？该操作可以通过撤销恢复。'),
      t('移除底图'),
      {
        type: 'warning',
        confirmButtonText: t('确认'),
        cancelButtonText: t('取消'),
      },
    )
  } catch {
    return
  }
  if (readonlyScene.value || currentScene !== designScene.value || activeLeaseId !== lease.value?.leaseId) return
  const commandBatchId = crypto.randomUUID()
  try {
    const response = await designUnderlayApi.attach(
      versionId.value,
      floorLogicalId.value,
      {
        sourceId: null,
        expectedFloorRevision: current.revisionNumber ?? 0,
        expectedContentRevision: currentScene.contentRevision,
        clientInstanceId,
        leaseId: activeLeaseId,
        commandBatchId,
      },
      `underlay-detach:${commandBatchId}`,
    )
    if (!response.history) throw new Error('Detach history is missing')
    history.push(buildUnderlayHistoryEntry(response.history, '移除底图'))
    touchHistory()
    cancelCalibration()
    await loadScene()
    sourceListRefreshKey.value += 1
    ElMessage.success(t('底图已移除，可使用撤销恢复'))
  } catch (error) {
    handleUnderlayWriteError(error)
    ElMessage.error(t('底图移除失败，请刷新后重试'))
  }
}

async function onSourceRemoved(
  sourceId: string,
  _versionContentRevision: number,
): Promise<void> {
  sourceListRefreshKey.value += 1
  if (sourceId === cadSourceId.value) {
    const {
      cadSourceId: _removedSource,
      cadParseJobId: _removedJob,
      excelSourceId: _removedExcelSource,
      excelPreflightJobId: _removedPreflightJob,
      matchJobId: _removedMatchJob,
      ...remainingQuery
    } = route.query
    cadReviewWorkspace.value = null
    cadReviewPanelVisible.value = false
    cadWizardVisible.value = false
    parseStatus.value = ''
    parseProgress.value = 0
    parseError.value = ''
    excelCadWizardVisible.value = false
    matchPanelVisible.value = false
    await router.replace({ query: remainingQuery })
  } else if (sourceId === excelSourceId.value) {
    const {
      excelSourceId: _removedExcelSource,
      excelPreflightJobId: _removedPreflightJob,
      matchJobId: _removedMatchJob,
      ...remainingQuery
    } = route.query
    excelCadWizardVisible.value = false
    matchPanelVisible.value = false
    await router.replace({ query: remainingQuery })
  }
  await loadScene()
}

async function loadContent(sourceId: string, current: () => boolean): Promise<void> {
  const blob = await designUnderlayApi.getContent(
    versionId.value,
    sourceId,
  )
  const bitmap = await decodeUnderlay(blob)
  if (!stage || !current()) {
    releaseDecodedUnderlay(bitmap)
    return
  }
  stage.setContent(bitmap, floor.value)
}

function beginCalibration(): void {
  if (readonlyScene.value) return
  if (!hasUnderlay.value || !stage?.getRasterSize()) return
  visible.value = true
  calibrationMode.value = true
  elementLayer?.setEnabled(false)
  resetCalibrationPoints()
}

function resetCalibrationPoints(): void {
  calibrationPoints.value = [
    { pixel: null },
    { pixel: null },
    { pixel: null },
  ]
  syncCalibrationStage()
}

function cancelCalibration(): void {
  calibrationMode.value = false
  stage?.setCalibrationSelection(false, [])
  elementLayer?.setEnabled(true)
}

function onCalibrationPoint(point: UnderlayPixelPoint): void {
  const index = calibrationPoints.value.findIndex((item) => !item.pixel)
  if (index < 0) return
  calibrationPoints.value[index] = {
    ...calibrationPoints.value[index]!,
    pixel: point,
  }
  syncCalibrationStage()
}

function syncCalibrationStage(): void {
  stage?.setCalibrationSelection(
    calibrationMode.value,
    calibrationPoints.value
      .map((item) => item.pixel)
      .filter((point): point is UnderlayPixelPoint => point !== null),
    onCalibrationPoint,
  )
}

async function saveCalibration(): Promise<void> {
  if (readonlyScene.value) return
  const currentFloor = floor.value
  const currentScene = designScene.value
  const activeLeaseId = lease.value?.leaseId
  const sourceId = currentFloor?.underlaySourceId
  const size = stage?.getRasterSize()
  const calibrationInput = calibrationState.value.input
  if (
    !currentFloor ||
    currentScene?.contentRevision === undefined ||
    !activeLeaseId ||
    leaseState.value !== 'owned' ||
    !sourceId ||
    !size ||
    !calibrationInput ||
    !calibrationWithinTolerance.value
  ) {
    ElMessage.warning(
      calibrationState.value.issue || t('验证点误差超过允许阈值，请重新选点或检查坐标'),
    )
    return
  }

  savingCalibration.value = true
  try {
    const commandBatchId = crypto.randomUUID()
    const response = await designUnderlayApi.calibrate(
      versionId.value,
      sourceId,
      {
        floorLogicalId: floorLogicalId.value,
        pageNumber: 1,
        pixelWidth: size.width,
        pixelHeight: size.height,
        point1: {
          pixelX: calibrationInput.point1.pixel.x,
          pixelY: calibrationInput.point1.pixel.y,
          worldX: Math.round(calibrationInput.point1.world.x),
          worldY: Math.round(calibrationInput.point1.world.y),
        },
        point2: {
          pixelX: calibrationInput.point2.pixel.x,
          pixelY: calibrationInput.point2.pixel.y,
          worldX: Math.round(calibrationInput.point2.world.x),
          worldY: Math.round(calibrationInput.point2.world.y),
        },
        validationPoint: {
          pixelX: calibrationInput.validationPoint.pixel.x,
          pixelY: calibrationInput.validationPoint.pixel.y,
          worldX: Math.round(calibrationInput.validationPoint.world.x),
          worldY: Math.round(calibrationInput.validationPoint.world.y),
        },
        expectedFloorRevision: currentFloor.revisionNumber ?? 0,
        expectedContentRevision: currentScene.contentRevision,
        clientInstanceId,
        leaseId: activeLeaseId,
        commandBatchId,
      },
      `underlay-calibrate:${commandBatchId}`,
    )
    if (!response.floor || !response.calibration || !response.history) {
      throw new Error('Calibration response is incomplete')
    }
    history.push(buildUnderlayHistoryEntry(response.history))
    touchHistory()
    floor.value = response.floor
    stage?.setFloor(response.floor)
    locked.value = true
    cancelCalibration()
    await loadScene()
    statusText.value = t('底图已加载并标定')
    ElMessage.success(
      t('标定已保存，验证误差 {error} mm', {
        error: response.calibration.validationErrorMillimeters ?? 0,
      }),
    )
  } catch (error) {
    handleUnderlayWriteError(error)
    ElMessage.error(t('标定未通过，请检查控制点和实际坐标'))
  } finally {
    savingCalibration.value = false
  }
}

function selectObjects(
  objects: readonly CanvasObjectRef[],
  mode: CanvasSelectionMode,
): void {
  if (calibrationMode.value) return
  const hierarchyObject = objects.find((object) =>
    object.ownerKind === 'Zone' || object.ownerKind === 'Aisle',
  )
  if (hierarchyObject) {
    selectedObjects.value = [hierarchyObject]
    inspectorTab.value = 'properties'
    elementLayer?.setSelected([hierarchyObject.logicalId])
    return
  }
  if (mode === 'replace') {
    selectedObjects.value = [...objects]
  } else {
    const selected = new Map(
      selectedObjects.value.map((item) => [item.logicalId, item]),
    )
    for (const object of objects) {
      if (selected.has(object.logicalId)) selected.delete(object.logicalId)
      else selected.set(object.logicalId, object)
    }
    selectedObjects.value = [...selected.values()]
  }
  elementLayer?.setSelected(
    selectedObjects.value.map((selection) => selection.logicalId),
  )
}

async function saveElement(payload: ElementPropertiesPayload): Promise<void> {
  const currentFloor = floor.value
  const element = selectedElement.value
  if (!currentFloor || !element || savingElement.value || readonlyScene.value) {
    return
  }
  savingElement.value = true
  try {
    const logicalId = element.revision?.logicalId
    if (!logicalId) throw new Error('Element logical identity is missing')
    const lockChanged = payload.manualCorrectionLocked !== undefined
    const before = {
      ...elementPropertiesPayload(element),
      ...(lockChanged
        ? { manualCorrectionLocked: Boolean(element.isManualCorrectionLocked) }
        : {}),
    }
    await applyEditorCommands([
      {
        type: 'UpdateProperties',
        targetLogicalId: logicalId,
        updateProperties: payload,
      },
    ])
    history.push({
      label: lockChanged
        ? (payload.manualCorrectionLocked ? '锁定人工校正' : '解除人工校正锁定')
        : '修改通用元素属性',
      undo: [
        {
          type: 'UpdateProperties',
          targetLogicalId: logicalId,
          updateProperties: before,
        },
      ],
      redo: [
        {
          type: 'UpdateProperties',
          targetLogicalId: logicalId,
          updateProperties: payload,
        },
      ],
    })
    touchHistory()
    await loadScene()
    ElMessage.success(t(lockChanged
      ? (payload.manualCorrectionLocked
          ? '人工校正已保存并锁定'
          : '人工校正锁定已解除')
      : '元素属性已保存'))
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error(t('元素保存失败，请刷新场景后重试'))
  } finally {
    savingElement.value = false
  }
}

async function removeElement(): Promise<void> {
  await removeSelected()
}

async function removeSelected(): Promise<void> {
  if (
    !floor.value ||
    selectedObjects.value.length === 0 ||
    savingElement.value ||
    readonlyScene.value
  ) return
  try {
    await ElMessageBox.confirm(
      `将 ${selectedObjects.value.length} 个草稿对象标记为待移除。保存后的撤销会写入补偿批次，是否继续？`,
      '批量删除',
      { type: 'warning' },
    )
  } catch {
    return
  }

  savingElement.value = true
  try {
    const batch = buildDeleteBatch(selectedSnapshots())
    await executeReversible('删除对象', batch)
    selectObjects([], 'replace')
    ElMessage.success('草稿对象已删除')
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error('对象删除失败，请刷新场景后重试')
  } finally {
    savingElement.value = false
  }
}

async function alignSelected(mode: AlignmentMode): Promise<void> {
  await runBatchTool(
    `对齐 ${selectedObjects.value.length} 个对象`,
    buildAlignmentBatch(selectedSnapshots(), mode),
  )
}

async function distributeSelected(mode: DistributionMode): Promise<void> {
  await runBatchTool(
    `等距分布 ${selectedObjects.value.length} 个对象`,
    buildDistributionBatch(selectedSnapshots(), mode),
  )
}

async function rotateSelected(degrees: number): Promise<void> {
  await runBatchTool(
    `旋转 ${selectedObjects.value.length} 个对象`,
    buildRotationBatch(selectedSnapshots(), degrees),
  )
}

async function copySelectedObjects(): Promise<void> {
  if (!objectCopyState.value.eligible || savingElement.value || readonlyScene.value) {
    ElMessage.warning(objectCopyState.value.reason || '当前选择不能复制')
    return
  }
  let plan
  try {
    plan = buildObjectCopyPlan(selectedCopySources(), activeRacks.value)
  } catch (error) {
    ElMessage.warning(error instanceof Error ? error.message : '当前选择不能复制')
    return
  }
  try {
    await ElMessageBox.confirm(
      `将复制 ${plan.elementLogicalIds.length} 个通用元素和 ${plan.expectedRackCopies} 个货架。通用元素保留几何、类型、父级和设计属性，清除唯一业务编码、业务链接与 CAD 来源；货架复制逐层规格和未绑定库位并生成新编码。操作作为一个原子批保存且可撤销，是否继续？`,
      '确认复制对象',
      {
        type: 'warning',
        confirmButtonText: '确认复制',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  savingElement.value = true
  try {
    const response = await applyEditorCommands(plan.commands)
    const affectedElementIds = new Set((response.affectedObjects ?? [])
      .map((affected) => affected.targetLogicalId)
      .filter((id): id is string => Boolean(id)))
    if (plan.elementLogicalIds.some((logicalId) => !affectedElementIds.has(logicalId))) {
      throw new Error('Copy response did not contain every generated element')
    }
    const rackLogicalIds = (response.affectedRacks ?? [])
      .map((rack) => rack.revision?.logicalId)
      .filter((id): id is string => Boolean(id))
    if (rackLogicalIds.length !== plan.expectedRackCopies) {
      throw new Error('Copy response did not contain every generated rack')
    }
    const copied = [
      ...plan.elementLogicalIds.map((logicalId) => ({
        logicalId,
        ownerKind: 'Element' as const,
      })),
      ...rackLogicalIds.map((logicalId) => ({
        logicalId,
        ownerKind: 'Rack' as const,
      })),
    ]
    history.push({
      label: `复制 ${copied.length} 个对象`,
      undo: copied.map(({ logicalId }) => ({
        type: 'DeleteObject',
        targetLogicalId: logicalId,
      })),
      redo: copied.map(({ logicalId }) => ({
        type: 'RestoreLogicalObject',
        targetLogicalId: logicalId,
      })),
    })
    touchHistory()
    await loadScene()
    selectObjects(copied, 'replace')
    ElMessage.success(`已复制 ${copied.length} 个草稿对象`)
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error('对象复制失败，请刷新场景后重试')
  } finally {
    savingElement.value = false
  }
}

async function mergeSelectedElements(): Promise<void> {
  const plan = elementMergeState.value.plan
  if (!plan) {
    ElMessage.warning(elementMergeState.value.error ?? '当前选择不能合并')
    return
  }
  try {
    await ElMessageBox.confirm(
      `将 ${plan.sourceLogicalIds.length + 1} 个通用元素合并为一个组合元素。保留首选对象 ${plan.survivorLogicalId}，其余对象标记为待移除；操作可撤销。是否继续？`,
      '确认合并',
      {
        type: 'warning',
        confirmButtonText: '确认合并',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  const saved = await runBatchTool(
    `合并 ${plan.sourceLogicalIds.length + 1} 个异常对象`,
    plan.batch,
  )
  if (saved) {
    selectObjects([
      { logicalId: plan.survivorLogicalId, ownerKind: 'Element' },
    ], 'replace')
  }
}

async function splitSelectedElement(): Promise<void> {
  const plan = elementSplitState.value.plan
  if (!plan) {
    ElMessage.warning(elementSplitState.value.error ?? '当前对象不能拆分')
    return
  }
  try {
    await ElMessageBox.confirm(
      `将组合元素拆分为 ${plan.partCount} 个独立元素。首个部件保留当前 LogicalId，其余 ${plan.splitLogicalIds.length} 个部件分配新 LogicalId；类型、父级、业务链接、设计属性和 CAD 来源将继承，操作可撤销。是否继续？`,
      '确认拆分',
      {
        type: 'warning',
        confirmButtonText: '确认拆分',
        cancelButtonText: '取消',
      },
    )
  } catch {
    return
  }

  const saved = await runBatchTool(
    `拆分 ${plan.partCount} 个异常部件`,
    plan.batch,
  )
  if (saved) {
    selectObjects([
      { logicalId: plan.groupLogicalId, ownerKind: 'Element' },
      ...plan.splitLogicalIds.map((logicalId) => ({
        logicalId,
        ownerKind: 'Element' as const,
      })),
    ], 'replace')
  }
}

async function moveCanvasObjects(
  object: CanvasObjectRef,
  delta: { x: number; y: number },
): Promise<void> {
  if (savingElement.value || readonlyScene.value) return
  const selected = selectedObjects.value.some(
    (selection) =>
      selection.logicalId === object.logicalId &&
      selection.ownerKind === object.ownerKind,
  )
  if (!selected) selectObjects([object], 'replace')
  let snapshots: EditorObjectSnapshot[]
  try {
    snapshots = selectedSnapshots()
  } catch {
    elementLayer?.setScene(designScene.value)
    ElMessage.error('拖动对象已失效，请刷新场景后重试')
    return
  }
  const batch = buildTranslationBatch(snapshots, delta.x, delta.y)
  if (batch.forward.length === 0) return

  savingElement.value = true
  elementLayer?.setEnabled(false)
  try {
    await executeReversible(
      `拖动 ${snapshots.length} 个对象`,
      batch,
    )
    ElMessage.success('对象位置已保存')
  } catch (error) {
    elementLayer?.setScene(designScene.value)
    if (!(error instanceof MasterStopped)) ElMessage.error('对象拖动保存失败，请刷新场景后重试')
  } finally {
    savingElement.value = false
    elementLayer?.setEnabled(
      !readonlyScene.value && canvasSelectionTool.value === 'select',
    )
  }
}

async function runBatchTool(
  label: string,
  batch: ReversibleCommandBatch,
): Promise<boolean> {
  if (savingElement.value || readonlyScene.value || batch.forward.length === 0) {
    return false
  }
  savingElement.value = true
  try {
    await executeReversible(label, batch)
    ElMessage.success(label)
    return true
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error(`${label}失败，请刷新场景后重试`)
    return false
  } finally {
    savingElement.value = false
  }
}

async function generateRackArray(
  payload: GenerateRackArrayPayload,
): Promise<void> {
  const rack = selectedRack.value
  const logicalId = rack?.revision?.logicalId
  if (
    !rack ||
    !logicalId ||
    !floor.value ||
    savingElement.value ||
    readonlyScene.value
  ) return
  const generatedCount = payload.rows * payload.columns - 1
  const firstCode = `${payload.codePrefix}${String(payload.startNumber).padStart(payload.codeDigits, '0')}`
  const lastCode = `${payload.codePrefix}${String(
    payload.startNumber + generatedCount - 1,
  ).padStart(payload.codeDigits, '0')}`
  try {
    await ElMessageBox.confirm(
      `模板货架 ${rack.rackCode} 计入阵列，将新增 ${generatedCount} 个货架（${firstCode} … ${lastCode}），并复制设计层与未绑定库位。是否继续？`,
      '生成货架阵列',
      { type: 'warning' },
    )
  } catch {
    return
  }

  savingElement.value = true
  try {
    const response = await applyEditorCommands([
      {
        type: 'GenerateRackArray',
        targetLogicalId: logicalId,
        generateRackArray: payload,
      },
    ])
    const generatedIds = (response.affectedRacks ?? [])
      .map((generated) => generated.revision?.logicalId)
      .filter((id): id is string => Boolean(id))
    if (generatedIds.length !== generatedCount) {
      throw new Error('Rack array response did not contain every generated rack')
    }
    history.push({
      label: '生成货架阵列',
      undo: generatedIds.map((targetLogicalId) => ({
        type: 'DeleteObject',
        targetLogicalId,
      })),
      redo: generatedIds.map((targetLogicalId) => ({
        type: 'RestoreLogicalObject',
        targetLogicalId,
      })),
    })
    touchHistory()
    await loadScene()
    ElMessage.success(`已新增 ${generatedCount} 个草稿货架`)
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error('货架阵列生成失败，请检查编码预览和当前楼层修订')
  } finally {
    savingElement.value = false
  }
}

async function undoSavedCommand(): Promise<void> {
  if (readonlyScene.value) return
  const entry = history.takeUndo()
  if (!entry || savingElement.value) return
  savingElement.value = true
  touchHistory()
  try {
    await executeHistoryAction(entry, 'Undo')
    history.completeUndo(entry)
    touchHistory()
    try {
      await loadScene()
    } catch {
      ElMessage.warning('撤销已保存，但场景刷新失败；请手动刷新')
      return
    }
    ElMessage.success(`已撤销：${entry.label}`)
  } catch (error) {
    history.cancelUndo(entry)
    handleUnderlayWriteError(error)
    if (!(error instanceof MasterStopped)) ElMessage.error(t('撤销失败，请刷新场景后重试'))
  } finally {
    savingElement.value = false
    touchHistory()
  }
}

async function redoSavedCommand(): Promise<void> {
  if (readonlyScene.value) return
  const entry = history.takeRedo()
  if (!entry || savingElement.value) return
  savingElement.value = true
  touchHistory()
  try {
    await executeHistoryAction(entry, 'Redo')
    history.completeRedo(entry)
    touchHistory()
    try {
      await loadScene()
    } catch {
      ElMessage.warning('重做已保存，但场景刷新失败；请手动刷新')
      return
    }
    ElMessage.success(`已重做：${entry.label}`)
  } catch (error) {
    history.cancelRedo(entry)
    handleUnderlayWriteError(error)
    if (!(error instanceof MasterStopped)) ElMessage.error(t('重做失败，请刷新场景后重试'))
  } finally {
    savingElement.value = false
    touchHistory()
  }
}

async function executeHistoryAction(
  entry: EditorHistoryEntry,
  direction: 'Undo' | 'Redo',
): Promise<void> {
  if (isUnderlayHistoryEntry(entry)) {
    const currentFloor = floor.value
    const currentScene = designScene.value
    const activeLeaseId = lease.value?.leaseId
    if (!currentFloor
      || currentScene?.contentRevision === undefined
      || !activeLeaseId
      || leaseState.value !== 'owned') {
      throw new Error('Underlay history requires an active edit lease')
    }
    const action = entry.underlayCompensation
    const pendingKey = direction === 'Undo'
      ? 'pendingUndoCommandBatchId'
      : 'pendingRedoCommandBatchId'
    const commandBatchId = action[pendingKey] ?? crypto.randomUUID()
    action[pendingKey] = commandBatchId
    await designUnderlayApi.compensate(
      versionId.value,
      floorLogicalId.value,
      {
        schemaVersion: 1,
        originalCommandBatchId: action.originalCommandBatchId,
        direction,
        commandBatchId,
        clientInstanceId,
        leaseId: activeLeaseId,
        expectedFloorRevision: currentFloor.revisionNumber ?? 0,
        expectedContentRevision: currentScene.contentRevision,
        historySha256: action.historySha256,
      },
      `underlay-history:${action.originalCommandBatchId}:${commandBatchId}`,
    )
    delete action[pendingKey]
    return
  }
  if (!isExcelCadHistoryEntry(entry)) {
    await applyEditorCommands(direction === 'Undo' ? entry.undo : entry.redo)
    return
  }
  const currentFloor = floor.value
  const currentScene = designScene.value
  const activeLeaseId = lease.value?.leaseId
  if (!currentFloor
    || currentScene?.contentRevision === undefined
    || !activeLeaseId
    || leaseState.value !== 'owned') {
    throw new Error('Excel/CAD history requires an active edit lease')
  }
  const action = entry.excelCadCompensation
  const pendingKey = direction === 'Undo'
    ? 'pendingUndoCommandBatchId'
    : 'pendingRedoCommandBatchId'
  const commandBatchId = action[pendingKey] ?? crypto.randomUUID()
  action[pendingKey] = commandBatchId
  await designExcelCadMatchApi.compensate(
    versionId.value,
    action.matchJobId,
    action.applyJobId,
    {
      schemaVersion: 2,
      direction,
      commandBatchId,
      clientInstanceId,
      leaseId: activeLeaseId,
      expectedFloorRevision: currentFloor.revisionNumber ?? 0,
      expectedContentRevision: currentScene.contentRevision,
      historySha256: action.historySha256,
    },
    `excel-cad-history:${action.applyJobId}:${commandBatchId}`,
  )
  delete action[pendingKey]
}

function handleUnderlayWriteError(error: unknown): void {
  const code = isAxiosError(error) ? error.response?.data?.code : undefined
  if (code === 'SPACE_EDIT_LEASE_LOST') loseEditLease()
  if (code === 'SPACE_FLOOR_REVISION_CONFLICT'
    || code === 'SPACE_VERSION_CONFLICT'
    || code === 'SPACE_CONCURRENCY_CONFLICT') {
    revisionConflict.value = true
  }
}

async function onExcelCadApplied(
  confirmation: ISpaceExcelCadApplyDto,
): Promise<void> {
  let entry: EditorHistoryEntry
  try {
    entry = buildExcelCadApplyHistoryEntry(confirmation)
  } catch {
    ElMessage.error('Excel–CAD 已写入，但可逆历史校验失败；请刷新并联系管理员')
    return
  }
  history.push(entry)
  touchHistory()
  try {
    await loadScene()
  } catch {
    ElMessage.warning('Excel–CAD 已写入历史，但场景刷新失败；请手动刷新')
    return
  }
  ElMessage.success('Excel–CAD 写入已加入公共撤销历史')
}

async function executeReversible(
  label: string,
  batch: ReversibleCommandBatch,
): Promise<void> {
  await applyEditorCommands(batch.forward)
  history.push({ label, undo: batch.reverse, redo: batch.redo ?? batch.forward })
  touchHistory()
  await loadScene()
}

function viewTicket() {
  const stamp = identityStamp()
  const scope = master.scope()
  const generation = editorGeneration
  return () => !disposed && generation === editorGeneration && stamp === identityStamp() &&
    scope.version === master.scope().version && scope.floor === master.scope().floor
}

function savedMaster() {
  unsavedEnvelope.value = null
  unsavedCodingEnvelope.value = null
  locationCodingPreview.value = null
  previousCoding.value = null
  revisionConflict.value = false
  saveState.value = 'saved'
  lastSavedAt.value = new Date()
}

const reasons: Record<string, string> = {
  SPACE_PERMISSION_DENIED: '当前没有编辑权限，恢复权限后可按原编号重试',
  SPACE_AUTHORITY_UNAVAILABLE: '权限服务暂不可用，稍后可按原编号重试',
  SPACE_COMMAND_CONFLICT: '命令发生冲突，请核对当前楼层后重新预览',
  SPACE_CODING_PROPOSAL_STALE: '草稿、来源引用或编码规则已更改，请对照原输入重新预览',
  SPACE_FLOOR_REVISION_CONFLICT: '楼层已更改，请刷新后重新预览',
  SPACE_VERSION_CONFLICT: '版本已更改，请对照原输入重新预览',
  SPACE_EDIT_LEASE_LOST: '编辑租约已失效，请重新领取后预览',
  SPACE_LOCATION_REFERENCED: '位置受保护，请保留原位置后重新预览',
  SPACE_SOURCE_PREDECESSOR_CONFLICT: '来源版本不一致，请核对原位置并重新预览',
  SPACE_SOURCE_REVISION_EXHAUSTED: '位置修订已达到上限，无法继续修改',
  SPACE_CODING_CONFLICT: '编码冲突，请核对原提案并重新预览',
  SOURCE_VERSION_FROZEN: '版本已冻结，请保留输入并选择可编辑草稿',
  SPACE_VERSION_STATE_INVALID: '当前设计版本不可编辑，请切换到可编辑草稿',
  SPACE_CODING_RULE_INVALID: '当前编码规则不可用，请核对范围后重新预览',
  SPACE_REQUEST_INVALID: '原命令条件无效，请核对输入后重新预览',
  TECHNICAL_RETRY: '事务已回滚，可以按原编号重试',
}

function currentRefusal(code: string) {
  return t(reasons[code] ?? '当前条件不允许登记，请核对输入、权限和引用后重新预览')
}

function masterFailed(error: unknown) {
  saveState.value = 'failed'
  revisionConflict.value = true
  const code = isAxiosError(error) ? error.response?.data?.code : undefined
  if (code === 'SPACE_EDIT_LEASE_LOST') loseEditLease()
  if (recoveryNotice.value) {
    ElMessage.warning(t(recoveryNotice.value))
    return
  }
  if (pendingMaster.value?.phase === 'UNKNOWN') {
    ElMessage.warning(t('提交结果尚未核实，请按原编号查回'))
    return
  }
  if (pendingMaster.value?.phase === 'UNREGISTERED') {
    ElMessage.info(recoveryReason.value ? currentRefusal(recoveryReason.value) : t('当前未登记，可按原编号重发或确认结束后重新预览'))
    return
  }
  ElMessage.error(t(pendingMaster.value?.phase === 'CONFLICT' ? '原编号已用于其他内容，请核对原命令' :
    reasons[code] ?? '未能写入，已保留输入供对照'))
}

async function submitMaster<T>(request: MasterRequest): Promise<T> {
  if (readonlyScene.value) throw new MasterStopped()
  if (!master.ready.value || pendingMaster.value || locationCodingBusy.value) throw new Error('请先处理原命令')
  const active = viewTicket()
  const current = master.ticket()
  const scope = master.scope()
  const envelope = request.elements ?? request.layout
  unsavedEnvelope.value = envelope
  try {
    const proposal = await masterApi.preview(scope, request)
    if (!current() || !active() || !checkMaster(scope, request, proposal)) throw new Error('未能核对变更预览')
    const approved = await masterReview.value?.review(proposal)
    if (!current() || !active()) throw new Error('编辑对象已改变')
    if (!approved) {
      unsavedEnvelope.value = null
      saveState.value = 'idle'
      throw new Error('已取消确认')
    }
    if (readonlyScene.value || lease.value?.leaseId !== envelope.leaseId ||
        floor.value?.revisionNumber !== proposal.baseFloorRevision ||
        designScene.value?.contentRevision !== proposal.baseContentRevision) throw new Error('请重新预览')
    saveState.value = 'saving'
    const result = await master.send('master', { ...request, proposalHash: proposal.proposalHash }, proposal.expected)
    if (!active()) throw new Error('编辑对象已改变')
    savedMaster()
    return result as T
  } catch (error) {
    if (active() && unsavedEnvelope.value?.commandBatchId === envelope.commandBatchId) masterFailed(error)
    throw new MasterStopped()
  }
}

async function applyEditorCommands(commands: readonly EditorCommandInput[]) {
  const currentFloor = floor.value
  const currentScene = designScene.value
  const leaseId = lease.value?.leaseId
  if (currentFloor?.revisionNumber == null || currentScene?.contentRevision == null || !leaseId || leaseState.value !== 'owned')
    throw new Error('请先加载草稿并领取当前楼层的编辑租约')
  const elements = designElementsApi.createEnvelope(currentFloor.revisionNumber, currentScene.contentRevision,
    currentScene.contentHash ?? undefined, clientInstanceId, leaseId, commands)
  return submitMaster<IApplySpaceElementCommandBatchResponse>({ elements })
}

async function applyLayoutCommands(commands: readonly LayoutCommandInput[]) {
  const currentFloor = floor.value
  const currentScene = designScene.value
  const leaseId = lease.value?.leaseId
  if (currentFloor?.revisionNumber == null || currentScene?.contentRevision == null || !leaseId || leaseState.value !== 'owned')
    throw new Error('请先加载草稿并领取当前楼层的编辑租约')
  const layout = designLayoutApi.createEnvelope(currentFloor.revisionNumber, currentScene.contentRevision,
    clientInstanceId, leaseId, commands)
  return submitMaster<IApplySpaceLayoutCommandBatchResponse>({ layout })
}

async function previewLocationCodes(request: { mode: string; scopeZoneLogicalId?: string }): Promise<void> {
  if (pendingMaster.value || savingElement.value || unsavedEnvelope.value || locationCodingBusy.value) return
  const currentFloor = floor.value
  const currentScene = designScene.value
  if (currentFloor?.revisionNumber == null || currentScene?.contentRevision == null || readonlyScene.value) return
  const scope = master.scope()
  const current = master.ticket()
  const input = { schemaVersion: 1, ...request, expectedFloorRevision: currentFloor.revisionNumber,
    expectedContentRevision: currentScene.contentRevision }
  locationCodingBusy.value = true
  try {
    const result = await designCodingApi.preview(scope.version, scope.floor, input)
    if (!current()) return
    if (!checkCoding(scope, input, result) || floor.value?.revisionNumber !== input.expectedFloorRevision ||
        designScene.value?.contentRevision !== input.expectedContentRevision) throw new Error('预览内容与当前草稿不一致')
    if (locationCodingPreview.value) previousCoding.value = locationCodingPreview.value
    locationCodingPreview.value = result
  } catch (error) {
    if (!current()) return
    if (locationCodingPreview.value) previousCoding.value = locationCodingPreview.value
    locationCodingPreview.value = null
    if (isAxiosError(error) && error.response?.data?.code === 'SPACE_CODING_PROPOSAL_STALE') {
      await loadScene()
      if (current()) ElMessage.error(t('楼层已变化，请对照原输入重新预览'))
    } else ElMessage.error(t('无法核对编码预览，草稿未写入'))
  } finally {
    if (current()) locationCodingBusy.value = false
  }
}

async function applyLocationCodes(): Promise<void> {
  const preview = locationCodingPreview.value
  const leaseId = lease.value?.leaseId
  if (!preview || !leaseId || leaseState.value !== 'owned' || pendingMaster.value || unsavedEnvelope.value ||
      readonlyScene.value || savingElement.value || locationCodingBusy.value) return
  const envelope = designCodingApi.createEnvelope(preview, clientInstanceId, leaseId)
  if (!checkCoding(master.scope(), envelope, preview) || preview.baseFloorRevision !== floor.value?.revisionNumber ||
      preview.baseContentRevision !== designScene.value?.contentRevision || preview.items.some(x => x.decision === 'conflict')) return
  const active = viewTicket()
  unsavedCodingEnvelope.value = envelope
  saveState.value = 'saving'
  locationCodingBusy.value = true
  try {
    const result = await master.send('coding', envelope, expectedCoding(envelope, preview)) as IApplySpaceLocationCodesResponse
    if (!active()) return
    savedMaster()
    await loadScene()
    if (active()) ElMessage.success(t('已写入 {count} 个草稿编码', { count: result.appliedCount }))
  } catch (error) {
    if (active()) masterFailed(error)
  } finally {
    if (active()) locationCodingBusy.value = false
  }
}

async function createLayout(intent: LayoutCreateIntent): Promise<void> {
  if (readonlyScene.value || savingElement.value) return
  const targetLogicalId = crypto.randomUUID()
  const command: LayoutCommandInput = {
    commandId: crypto.randomUUID(),
    type: intent.type,
    targetLogicalId,
  }
  if (intent.type === 'CreateZone') command.createZone = intent.payload
  if (intent.type === 'CreateAisle') command.createAisle = intent.payload
  if (intent.type === 'CreateRack') command.createRack = intent.payload

  savingElement.value = true
  try {
    const response = await applyLayoutCommands([command])
    await loadScene()
    if (intent.type === 'CreateRack') {
      selectObjects([{ logicalId: targetLogicalId, ownerKind: 'Rack' }], 'replace')
    }
    const locationCount = response.affectedLocations?.length ?? 0
    ElMessage.success(
      intent.type === 'CreateRack'
        ? `货架已创建，并生成 ${locationCount} 个设计态库位`
        : `${intent.type === 'CreateZone' ? '库区' : '巷道'}已创建并保存`,
    )
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error('业务构件创建失败；未完成的幂等命令包已保留用于恢复')
  } finally {
    savingElement.value = false
  }
}

async function updateLayout(
  type: 'UpdateZone' | 'UpdateAisle' | 'UpdateRack',
  payload: ISpaceUpdateLayoutZoneDto | ISpaceUpdateLayoutAisleDto | ISpaceUpdateLayoutRackDto,
): Promise<void> {
  const targetLogicalId = selectedLayoutObject.value?.revision?.logicalId
  if (!targetLogicalId || readonlyScene.value || savingElement.value) return
  const command: LayoutCommandInput = {
    commandId: crypto.randomUUID(),
    type,
    targetLogicalId,
  }
  if (type === 'UpdateZone') command.updateZone = payload as ISpaceUpdateLayoutZoneDto
  if (type === 'UpdateAisle') command.updateAisle = payload as ISpaceUpdateLayoutAisleDto
  if (type === 'UpdateRack') command.updateRack = payload as ISpaceUpdateLayoutRackDto
  savingElement.value = true
  try {
    await applyLayoutCommands([command])
    await loadScene()
    ElMessage.success('业务构件修改已保存')
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error('业务构件修改失败；未同步命令已保留，可刷新重放或导出')
  } finally {
    savingElement.value = false
  }
}

async function removeLayout(): Promise<void> {
  const selection = selectedObjects.value[0]
  if (!selection || !['Zone', 'Aisle', 'Rack'].includes(selection.ownerKind) ||
    readonlyScene.value || savingElement.value) return
  const label = selection.ownerKind === 'Zone' ? '库区' : selection.ownerKind === 'Aisle' ? '巷道' : '货架'
  try {
    await ElMessageBox.confirm(
      `删除${label}将同时把其活动子构件标记为待删除。此操作只写入当前 Draft，不直接修改 Published/WMS。`,
      `确认级联删除${label}`,
      { type: 'warning', confirmButtonText: '确认级联删除', cancelButtonText: '取消' },
    )
  } catch {
    return
  }
  savingElement.value = true
  try {
    await applyLayoutCommands([{
      commandId: crypto.randomUUID(),
      type: `Delete${selection.ownerKind}`,
      targetLogicalId: selection.logicalId,
      deleteObject: { cascade: true },
    }])
    selectedObjects.value = []
    await loadScene()
    ElMessage.success(`${label}及其子构件已在 Draft 中标记删除`)
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error(`${label}删除失败；Draft 未发生部分写入`)
  } finally {
    savingElement.value = false
  }
}

function isLayoutEnvelope(
  envelope: EditorCommandEnvelope | LayoutCommandEnvelope,
): envelope is LayoutCommandEnvelope {
  return envelope.commands.some((command) =>
    ['CreateZone', 'CreateAisle', 'CreateRack', 'UpdateZone', 'UpdateAisle', 'UpdateRack', 'DeleteZone', 'DeleteAisle', 'DeleteRack'].includes(command.type),
  )
}

async function applyCadReviewChanges(changeIds: string[]): Promise<void> {
  const workspace = cadReviewWorkspace.value
  const currentFloor = floor.value
  const leaseId = lease.value?.leaseId
  if (!workspace?.sourceId || !workspace.cadParseJobId || !currentFloor ||
    !leaseId || readonlyScene.value || changeIds.length === 0) return
  const commandBatchId = crypto.randomUUID()
  saveState.value = 'saving'
  try {
    const response = await designCadParseApi.applyReviewChanges(
      versionId.value,
      workspace.sourceId,
      workspace.cadParseJobId,
      {
        commandBatchId,
        clientInstanceId,
        leaseId,
        expectedFloorRevision: currentFloor.revisionNumber ?? 0,
        expectedContentRevision: workspace.editorContentRevision,
        expectedContentHash: workspace.editorContentHash,
        workspaceSha256: workspace.workspaceSha256,
        changeIds,
      },
    )
    let cadHistory
    try {
      cadHistory = buildCadApplyHistoryEntry(response)
    } catch {
      cadHistory = undefined
    }
    if (cadHistory) {
      history.push(cadHistory)
      touchHistory()
    }
    saveState.value = 'saved'
    lastSavedAt.value = new Date()
    cadReviewWorkspace.value = null
    await loadScene()
    if (cadHistory) {
      ElMessage.success(`已确认并原子合入 ${response.appliedChangeCount} 项 CAD 变更，可撤销`)
    } else {
      stopLeaseRenewal()
      leaseState.value = 'lost'
      ElMessage.error('CAD 变更已合入，但历史响应无效；工作台已保护性切换为只读')
    }
  } catch (error) {
    saveState.value = 'failed'
    const code = isAxiosError(error) ? error.response?.data?.code : undefined
    if (code === 'SPACE_PARSE_CHANGESET_STALE') {
      ElMessage.error('当前 Draft 已变化；CAD 变更集未写入，请重新解析')
    } else if (code === 'SPACE_EDIT_LEASE_LOST') {
      loseEditLease()
    }
  }
}

async function retryUnsavedEnvelope(resend = false): Promise<void> {
  if (!pendingMaster.value || saveState.value === 'saving') return
  const active = viewTicket()
  const record = pendingMaster.value
  if (resend || record.phase === 'ROLLED_BACK') {
    const original = unsavedEnvelope.value ?? unsavedCodingEnvelope.value
    if (editBlocked.value || !sameSpaceId(original?.leaseId, lease.value?.leaseId) ||
      !await checkEditAccess('refresh') || !active() || pendingMaster.value !== record || editBlocked.value) return
  }
  saveState.value = 'saving'
  try {
    if (resend) await master.retryUnregistered()
    else await master.recover()
    if (!active()) return
    // 另一页仍持锁时保留本页的查回入口，等存档同步或稍后再核对清除。
    if (master.verifiedPending.value) saveState.value = 'saved'
    else savedMaster()
    await loadScene()
    if (active()) ElMessage.success(t('已核对原命令结果'))
  } catch (error) {
    if (!active()) return
    masterFailed(error)
  }
}

async function endUnregistered(): Promise<void> {
  if (saveState.value === 'saving' || pendingMaster.value?.phase !== 'UNREGISTERED') return
  const active = viewTicket()
  saveState.value = 'saving'
  const ended = await master.endUnregistered(() => window.confirm(t(
    '确认结束这次未登记的操作？原输入会保留供对照。迟到的原请求仍可能生效，请核对最新楼层后再确认。',
  )))
  if (!active()) return
  saveState.value = 'failed'
  if (ended) await refreshAndReplayUnsaved(true)
  else if (!pendingMaster.value) {
    savedMaster()
    await loadScene()
    if (active()) ElMessage.success(t('已核对原命令结果'))
  } else if (pendingMaster.value.phase !== 'UNREGISTERED' || recoveryNotice.value) masterFailed(null)
}

async function discardConfirmed() {
  const active = viewTicket()
  try {
    await master.discard()
    return active()
  } catch (error) {
    if (active()) masterFailed(error)
    return false
  }
}

async function refreshAndReplayUnsaved(ended = false): Promise<void> {
  if (needsLookup.value || saveState.value === 'saving') return
  const active = viewTicket()
  const envelope = unsavedEnvelope.value
  const codingEnvelope = unsavedCodingEnvelope.value
  const original = envelope ?? codingEnvelope
  if (!original) return
  const previousScene = designScene.value
  const sequence = sceneRequest + 1
  saveState.value = 'saving'
  await loadScene()
  if (!active()) return
  saveState.value = 'failed'
  if (editBlocked.value || sequence !== sceneRequest || designScene.value === previousScene ||
      envelope !== unsavedEnvelope.value || codingEnvelope !== unsavedCodingEnvelope.value) return
  // 原请求可能先于刷新到达。此时不能给同一份输入自动换前驱再办一次。
  if (ended && (floor.value?.revisionNumber !== original.expectedFloorRevision ||
      designScene.value?.contentRevision !== original.expectedContentRevision)) {
    await discardUnsavedEnvelope(false)
    ElMessage.warning(t('草稿已变化，请先核对原输入和当前结果，再选择要重新预览的改动'))
    return
  }
  if (codingEnvelope) {
    if (!await discardConfirmed()) return
    unsavedCodingEnvelope.value = null
    if (locationCodingPreview.value) previousCoding.value = locationCodingPreview.value
    locationCodingPreview.value = null
    revisionConflict.value = false
    saveState.value = 'idle'
    await previewLocationCodes({
      mode: codingEnvelope.mode,
      scopeZoneLogicalId: codingEnvelope.scopeZoneLogicalId,
    })
    return
  }
  if (!envelope) return
  const layoutEnvelope = isLayoutEnvelope(envelope)
  const editorCommands = layoutEnvelope
    ? []
    : envelope.commands.map(({ commandId: _commandId, ...command }) => command)
  const layoutCommands = layoutEnvelope
    ? envelope.commands.map((command) => ({ ...command, commandId: '' }))
    : []
  if (!await discardConfirmed()) return
  revisionConflict.value = false
  unsavedEnvelope.value = null
  try {
    if (layoutEnvelope) await applyLayoutCommands(layoutCommands)
    else await applyEditorCommands(editorCommands)
    await loadScene()
    ElMessage.success('已基于最新楼层修订重放命令')
  } catch {
    // applyEditorCommands keeps the replacement envelope available for recovery.
  }
}

async function discardUnsavedEnvelope(notify = true): Promise<void> {
  if (needsLookup.value || saveState.value === 'saving') return
  if (!await discardConfirmed()) return
  locationCodingPreview.value = null
  unsavedEnvelope.value = null
  unsavedCodingEnvelope.value = null
  revisionConflict.value = false
  saveState.value = 'idle'
  if (notify) ElMessage.info('本地未同步命令已放弃')
}

function selectedSnapshots(): EditorObjectSnapshot[] {
  const scene = designScene.value
  if (!scene) return []
  const editorSelections = selectedObjects.value.filter(
    (selection): selection is CanvasObjectRef & { ownerKind: 'Element' | 'Rack' } =>
      selection.ownerKind === 'Element' || selection.ownerKind === 'Rack',
  )
  const drawables = new Map<string, ElementCanvasDrawable[]>()
  for (const drawable of buildElementCanvasPlan(scene)) {
    const candidates = drawables.get(drawable.logicalId) ?? []
    candidates.push(drawable)
    drawables.set(drawable.logicalId, candidates)
  }
  return editorSelections.map((selection) => {
    const objectDrawables = drawables.get(selection.logicalId)
    const source =
      selection.ownerKind === 'Rack'
        ? activeRacks.value.find(
            (rack) => rack.revision?.logicalId === selection.logicalId,
          )
        : activeElements.value.find(
            (element) => element.revision?.logicalId === selection.logicalId,
          )
    if (!objectDrawables?.length || !source) {
      throw new Error(`Selected object ${selection.logicalId} is unavailable`)
    }
    const objectBounds = objectDrawables.map(drawableBounds)
    return {
      logicalId: selection.logicalId,
      ownerKind: selection.ownerKind,
      x: source.x ?? 0,
      y: source.y ?? 0,
      z: source.z ?? 0,
      rotationZ: source.rotationZ ?? 0,
      bounds: {
        minX: Math.min(...objectBounds.map((bounds) => bounds.minX)),
        maxX: Math.max(...objectBounds.map((bounds) => bounds.maxX)),
        minY: Math.min(...objectBounds.map((bounds) => bounds.minY)),
        maxY: Math.max(...objectBounds.map((bounds) => bounds.maxY)),
      },
    }
  })
}

function selectedCopySources(): ObjectCopySource[] {
  const scene = designScene.value
  if (!scene) return []
  return selectedObjects.value.map((selection) => {
    if (selection.ownerKind === 'Element') {
      const element = activeElements.value.find(
        (candidate) => candidate.revision?.logicalId === selection.logicalId,
      )
      if (!element) throw new Error(`Selected element ${selection.logicalId} is unavailable`)
      const revisionId = element.revision?.revisionId?.toLowerCase()
      const attributes = (scene.elementAttributes ?? [])
        .filter((attribute) =>
          attribute.elementRevisionId?.toLowerCase() === revisionId)
        .map((attribute) => ({
          namespace: attribute.namespace ?? '',
          key: attribute.key ?? '',
          valueType: attribute.valueType ?? 'String',
          value: attribute.value,
          unit: attribute.unit,
        }))
      return { ownerKind: 'Element' as const, element, attributes }
    }
    if (selection.ownerKind === 'Rack') {
      const rack = activeRacks.value.find(
        (candidate) => candidate.revision?.logicalId === selection.logicalId,
      )
      if (!rack) throw new Error(`Selected rack ${selection.logicalId} is unavailable`)
      const hasActiveLevel = (scene.rackLevels ?? []).some((level) =>
        level.rackLogicalId === selection.logicalId &&
        level.revision?.lifecycleState === 'Active')
      return { ownerKind: 'Rack' as const, rack, hasActiveLevel }
    }
    throw new Error('Only common elements and racks can be copied')
  })
}

function drawableBounds(drawable: ElementCanvasDrawable) {
  if (drawable.kind === 'polygon') {
    const xs = drawable.points.map((point) => point.x)
    const ys = drawable.points.map((point) => point.y)
    return {
      minX: Math.min(...xs),
      maxX: Math.max(...xs),
      minY: Math.min(...ys),
      maxY: Math.max(...ys),
    }
  }
  const radians = (drawable.rotationZ * Math.PI) / 180
  const halfX =
    Math.abs(Math.cos(radians)) * drawable.width / 2 +
    Math.abs(Math.sin(radians)) * drawable.depth / 2
  const halfY =
    Math.abs(Math.sin(radians)) * drawable.width / 2 +
    Math.abs(Math.cos(radians)) * drawable.depth / 2
  return {
    minX: drawable.centerX - halfX,
    maxX: drawable.centerX + halfX,
    minY: drawable.centerY - halfY,
    maxY: drawable.centerY + halfY,
  }
}

function elementPropertiesPayload(
  element: ISpaceSceneElementDto,
): ElementPropertiesPayload {
  return sceneElementPropertiesPayload(element, selectedAttributes.value)
}

function touchHistory(): void {
  historyRevision.value++
}

function updateViewportWidth(): void {
  viewportWidth.value = window.innerWidth
}

function invalidateLease(version?: string, logicalId?: string) {
  editRequest++
  stopLeaseRenewal()
  const owned = leaseState.value === 'owned' ? lease.value : null
  lease.value = null
  leaseState.value = 'released'
  compatibilityReason.value = checkingVersion
  if (version && logicalId && owned?.leaseId && sameSpaceId(owned.modelVersionId, version) &&
    sameSpaceId(owned.floorLogicalId, logicalId)) {
    void designLeaseApi.release(version, logicalId, owned.leaseId, clientInstanceId).catch(() => undefined)
  }
}

function validLease(result: SpaceEditLease, version: string, logicalId: string, previousId?: string) {
  const required = ['modelVersionId', 'floorLogicalId', 'clientInstanceId', 'leaseId', 'expiresAtUtc',
    'isAvailable', 'isOwnedByCurrentActor']
  return result && required.every(field => Object.hasOwn(result, field)) &&
    sameSpaceId(result.modelVersionId, version) && sameSpaceId(result.floorLogicalId, logicalId) &&
    sameSpaceId(result.clientInstanceId, clientInstanceId) && !!spaceId(result.leaseId) &&
    (!previousId || sameSpaceId(previousId, result.leaseId)) &&
    result.isAvailable === false && result.isOwnedByCurrentActor === true &&
    typeof result.expiresAtUtc === 'string' && Date.parse(result.expiresAtUtc) > Date.now()
}

// 场景重载、重获、接管和续租都要核对当前对象。过期请求的成功与失败都不更新新页面。
async function checkEditAccess(action: 'refresh' | 'acquire' | 'takeover' | 'renew', reason = '') {
  const sequence = ++editRequest
  const active = viewTicket()
  const scene = designScene.value
  const version = versionId.value
  const logicalId = floorLogicalId.value
  const current = () => active() && sequence === editRequest && scene === designScene.value
  compatibilityReason.value = checkingVersion
  if (!scene || !sameSpaceId(scene.modelVersionId, version) ||
    !sameSpaceId(scene.floor?.revision?.logicalId, logicalId)) {
    compatibilityReason.value = '只读：请重新加载当前楼层。'
    return false
  }
  const view = await designProjectApi.getVersionCompatibility(version).catch(() => null)
  if (!current()) return false
  const blocked = versionReadOnlyReason({
    kind: 'scene', versionId: version, siteId: scene.siteId, status: scene.versionStatus,
    contentRevision: scene.contentRevision,
  }, view)
  if (blocked || scene.versionStatus !== 'Draft') {
    invalidateLease(version, logicalId)
    compatibilityReason.value = blocked || '只读：工作台仅支持编辑草稿。'
    return false
  }
  compatibilityReason.value = ''
  if (narrowReadonly.value) return false
  if (action === 'refresh') return true
  const previous = action === 'renew' ? lease.value?.leaseId : undefined
  if (action === 'renew' && (!previous || leaseState.value !== 'owned')) return false
  if (action !== 'renew') leaseState.value = 'loading'
  try {
    const result = action === 'takeover'
      ? await designLeaseApi.takeover(version, logicalId, clientInstanceId, reason)
      : previous
        ? await designLeaseApi.renew(version, logicalId, previous, clientInstanceId)
        : await designLeaseApi.acquire(version, logicalId, clientInstanceId)
    if (!current()) return false
    if (!validLease(result, version, logicalId, previous)) {
      loseEditLease()
      return false
    }
    lease.value = result
    leaseState.value = 'owned'
    startLeaseRenewal(result)
    return true
  } catch (error) {
    if (!current()) return false
    if (isProblemCode(error, 'SPACE_EDIT_LEASE_HELD')) {
      const held = await designLeaseApi.get(version, logicalId).catch(() => null)
      if (!current()) return false
      if (!held || !sameSpaceId(held.modelVersionId, version) || !sameSpaceId(held.floorLogicalId, logicalId)) {
        loseEditLease()
        return false
      }
      lease.value = held
      leaseState.value = 'held'
    } else {
      loseEditLease()
    }
    return false
  }
}

async function takeoverEditLease(): Promise<void> {
  const active = viewTicket()
  const sequence = editRequest
  try {
    const { value } = await ElMessageBox.prompt(
      '请填写接管原因。接管会中断现有会话并写入审计记录。',
      '申请接管编辑租约',
      { inputValidator: (input) => Boolean(input.trim()) || '接管原因不能为空' },
    )
    if (active() && sequence === editRequest && !narrowReadonly.value)
      await checkEditAccess('takeover', value.trim())
  } catch (error) {
    if (active() && sequence === editRequest && error !== 'cancel' && error !== 'close')
      ElMessage.error('接管失败，请刷新租约状态或联系当前持有人')
  }
}

function startLeaseRenewal(result: SpaceEditLease): void {
  stopLeaseRenewal()
  const owned = lease.value
  leaseExpiryTimer = window.setTimeout(() => {
    if (!disposed && owned === lease.value) loseEditLease()
  }, Date.parse(result.expiresAtUtc!) - Date.now())
  leaseRenewTimer = window.setInterval(() => {
    if (leaseState.value === 'owned' && !loading.value && !compatibilityReason.value)
      void checkEditAccess('renew')
  }, 30_000)
}

function stopLeaseRenewal(): void {
  if (leaseRenewTimer !== null) window.clearInterval(leaseRenewTimer)
  window.clearTimeout(leaseExpiryTimer)
  leaseRenewTimer = null
  leaseExpiryTimer = undefined
}

function loseEditLease(): void {
  invalidateLease()
  leaseState.value = 'lost'
  compatibilityReason.value = '只读：编辑租约已失效，请重新核对版本。'
  ElMessage.error('编辑租约已丢失，工作台已切换为只读，可导出本地恢复草稿')
}

function exportRecoveryDraft(): void {
  const payload = {
    schemaVersion: 1,
    exportedAtUtc: new Date().toISOString(),
    versionId: versionId.value,
    floorLogicalId: floorLogicalId.value,
    clientInstanceId,
    envelope: unsavedEnvelope.value,
    codingEnvelope: unsavedCodingEnvelope.value,
  }
  const anchor = document.createElement('a')
  anchor.href = URL.createObjectURL(
    new Blob([JSON.stringify(payload, null, 2)], { type: 'application/json' }),
  )
  anchor.download = `space-recovery-${floorLogicalId.value}.json`
  anchor.click()
  URL.revokeObjectURL(anchor.href)
}

async function monitorCadParse(): Promise<void> {
  parseStartedAt.value = new Date()
  parseElapsedTimer = window.setInterval(() => {
    const started = parseStartedAt.value
    if (!started) return
    parseElapsed.value = `${Math.max(0, Math.floor((Date.now() - started.getTime()) / 1000))}s`
  }, 1_000)
  for (let attempt = 0; attempt < 450 && !disposed; attempt++) {
    try {
      const parse = await designCadParseApi.get(
        versionId.value,
        cadSourceId.value,
        cadParseJobId.value,
      )
      parseStatus.value = parse.status
      parseProgress.value = parse.status === 'Queued' ? 5 : parse.status === 'Running' ? 50 : 100
      if (parse.status === 'Succeeded') {
        const raw = await designCadParseApi.getReviewWorkspace(
          versionId.value,
          cadSourceId.value,
          cadParseJobId.value,
        )
        cadReviewWorkspace.value = parseCadReviewWorkspace(JSON.stringify(raw))
        cadReviewPanelVisible.value = true
        parseError.value = ''
        stopParseElapsed()
        return
      }
      if (parse.status === 'Failed' || parse.status === 'Cancelled') {
        parseError.value = parse.lastErrorSummary || parse.lastErrorCode || 'CAD 解析失败，当前 Draft 未变更。'
        stopParseElapsed()
        return
      }
    } catch (error) {
      parseError.value = isAxiosError(error)
        ? String(error.response?.data?.detail ?? error.message)
        : 'CAD 解析状态加载失败'
    }
    await delay(2_000)
  }
  stopParseElapsed()
}

async function cancelCadParse(): Promise<void> {
  if (readonlyScene.value) return
  if (!cadSourceId.value || !cadParseJobId.value) return
  await designCadParseApi.cancel(
    versionId.value,
    cadSourceId.value,
    cadParseJobId.value,
  )
}

async function retryCadParse(): Promise<void> {
  if (readonlyScene.value || !cadSourceId.value || !cadParseJobId.value || !await checkEditAccess('refresh')) return
  try {
    const retried = await designCadParseApi.retry(
      versionId.value,
      cadSourceId.value,
      cadParseJobId.value,
    )
    await router.replace({
      query: { ...route.query, cadParseJobId: retried.jobId },
    })
    parseStatus.value = retried.status
    parseError.value = ''
    void monitorCadParse()
  } catch {
    ElMessage.error('CAD 解析重试失败，当前 Draft 未变更')
  }
}

function stopParseElapsed(): void {
  if (parseElapsedTimer !== null) window.clearInterval(parseElapsedTimer)
  parseElapsedTimer = null
}

function openCadReviewWorkspace(): void {
  inspectorTab.value = 'issues'
  if (cadReviewWorkspace.value) cadReviewPanelVisible.value = true
  else chooseCadReviewArtifact()
}

function openRuleOnlyCreation(sourceId = ''): void {
  inspectorTab.value = 'issues'
  aiGenerationSourceId.value = sourceId
  aiGenerationPanelVisible.value = true
  cadReviewPanelVisible.value = false
  ElMessage.info('请在 RuleOnly 模式中选择已上传 CAD 来源和货架模板；结果确认后才写入 Draft。')
}

async function createComponent(presetId: SpaceStudioComponentPresetId): Promise<void> {
  if (readonlyScene.value || savingElement.value) return
  const logicalId = crypto.randomUUID()
  const point = canvasPointerWorld.value
  const x = Math.round((point?.x ?? 0) - 500)
  const y = Math.round((point?.y ?? 0) - 500)
  const creation = buildSpaceStudioComponentCreationPlan(
    presetId,
    logicalId,
    x,
    y,
  )
  savingElement.value = true
  try {
    await executeReversible(`创建${creation.preset.label}`, creation.batch)
    const created = designScene.value && buildElementCanvasPlan(designScene.value).find(
      item => item.logicalId === logicalId,
    )
    if (created) selectObjects([{ logicalId, ownerKind: 'Element' }], 'replace')
    ElMessage.success(`${creation.preset.label} 已创建，可在属性面板继续调整`)
  } catch (error) {
    if (!(error instanceof MasterStopped)) ElMessage.error(`${creation.preset.label} 创建失败，命令包已保留用于恢复`)
  } finally {
    savingElement.value = false
  }
}

async function openValidationWorkflow(): Promise<void> {
  if (readonlyScene.value) return
  await router.push({
    path: '/space/publish',
    query: {
      siteId: designScene.value?.siteId ?? '',
      versionId: versionId.value,
      action: 'validate',
    },
  })
}

async function openPublishWorkflow(): Promise<void> {
  if (readonlyScene.value) return
  if (!publishReady.value) {
    inspectorTab.value = 'issues'
    ElMessage.warning('请补齐货架编码，并清除当前来源中的 Blocking 问题')
  }
  await router.push({
    path: '/space/publish',
    query: {
      siteId: designScene.value?.siteId ?? '',
      versionId: versionId.value,
      action: 'publish',
    },
  })
}

function showShortcutHelp(): void {
  void ElMessageBox.alert(
    'Ctrl/Cmd+Z 撤销 · Ctrl/Cmd+Y 重做 · Ctrl/Cmd+A 全选可批量对象 · Delete 删除 · Esc 清空选择/取消重画 · V 选择 · H 平移 · M 测量 · R 重画选中通用元素 · 重画中 Enter 完成、Backspace 回退顶点 · G 定位下一个 Open 问题 · Ctrl/Cmd+S 查看保存状态 · ? 快捷键帮助',
    'Space Studio 快捷键',
  )
}

function onInspectorTabKeydown(event: KeyboardEvent): void {
  const currentIndex = inspectorTabs.indexOf(inspectorTab.value)
  let nextIndex = currentIndex
  if (event.key === 'ArrowRight') nextIndex = (currentIndex + 1) % inspectorTabs.length
  else if (event.key === 'ArrowLeft') {
    nextIndex = (currentIndex - 1 + inspectorTabs.length) % inspectorTabs.length
  } else if (event.key === 'Home') nextIndex = 0
  else if (event.key === 'End') nextIndex = inspectorTabs.length - 1
  else return
  event.preventDefault()
  inspectorTab.value = inspectorTabs[nextIndex]!
  const tabs = (event.currentTarget as HTMLElement).parentElement
    ?.querySelectorAll<HTMLElement>('[role="tab"]')
  tabs?.[nextIndex]?.focus()
}

function onStudioKeydown(event: KeyboardEvent): void {
  const target = event.target as HTMLElement | null
  if (target?.matches('input, textarea, select, [contenteditable="true"]') ||
      target?.closest('.el-dialog, .el-message-box, .el-input, .el-select')) {
    return
  }
  const key = event.key.toLowerCase()
  if (redrawSession.value) {
    if (key === 'escape') {
      event.preventDefault()
      cancelElementRedraw()
    } else if (key === 'enter' && projectionMode.value === '2d') {
      event.preventDefault()
      void completeElementRedraw()
    } else if (key === 'backspace' && projectionMode.value === '2d') {
      event.preventDefault()
      removeLastRedrawPoint()
    }
    return
  }
  if ((event.ctrlKey || event.metaKey) && key === 'z') {
    event.preventDefault()
    void (event.shiftKey ? redoSavedCommand() : undoSavedCommand())
  } else if ((event.ctrlKey || event.metaKey) && key === 'y') {
    event.preventDefault()
    void redoSavedCommand()
  } else if (key === 'delete' && selectedLayoutObject.value &&
    selectedObjects.value.length === 1 && !readonlyScene.value) {
    event.preventDefault()
    void removeLayout()
  } else if (key === 'delete' && !readonlyScene.value) {
    event.preventDefault()
    void removeSelected()
  } else if (key === 'escape') {
    selectObjects([], 'replace')
    selectCanvasTool('select')
  } else if (key === 'v') {
    selectCanvasTool('select')
  } else if (key === 'h') {
    selectCanvasTool('pan')
  } else if (key === 'm') {
    selectCanvasTool('measure')
  } else if (key === 'r') {
    event.preventDefault()
    startElementRedraw()
  } else if ((event.ctrlKey || event.metaKey) && key === 'a') {
    event.preventDefault()
    selectObjects(
      [
        ...activeElements.value
          .map((item) => item.revision?.logicalId)
          .filter((id): id is string => Boolean(id))
          .map((logicalId) => ({ logicalId, ownerKind: 'Element' as const })),
        ...activeRacks.value
          .map((item) => item.revision?.logicalId)
          .filter((id): id is string => Boolean(id))
          .map((logicalId) => ({ logicalId, ownerKind: 'Rack' as const })),
      ],
      'replace',
    )
  } else if ((event.ctrlKey || event.metaKey) && key === 's') {
    event.preventDefault()
    ElMessage.info(saveLabel.value)
  } else if (key === 'g') {
    event.preventDefault()
    focusNextCadReviewItem()
  } else if (key === '?' || (key === '/' && event.shiftKey)) {
    event.preventDefault()
    showShortcutHelp()
  }
}

function isProblemCode(error: unknown, code: string): boolean {
  return isAxiosError(error) && error.response?.data?.code === code
}

function formatTime(value?: string): string {
  if (!value) return '—'
  return new Date(value).toLocaleTimeString()
}

function delay(milliseconds: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, milliseconds))
}

function protectPendingDraftWork(event: BeforeUnloadEvent): void {
  if (!pendingWarehouseTemplateApply.value &&
    !unsavedEnvelope.value &&
    !unsavedCodingEnvelope.value &&
    !redrawSession.value) return
  event.preventDefault()
  event.returnValue = ''
}

function tabClientInstanceId(): string {
  const key = 'cp6-space-studio-client-instance'
  try {
    const existing = window.sessionStorage.getItem(key)
    if (existing) return existing
    const created = crypto.randomUUID()
    window.sessionStorage.setItem(key, created)
    return created
  } catch {
    return crypto.randomUUID()
  }
}
</script>

<template>
  <div class="underlay-editor space-studio" v-loading="loading">
    <SpaceMasterReview ref="masterReview" />
    <header class="studio-titlebar">
      <div class="studio-brand">CP6 <span>Space Studio</span></div>
      <div>
        <strong>{{ floor?.floorCode || '楼层' }}</strong>
        <span> / {{ designScene?.versionStatus || 'Draft' }} · r{{ floor?.revisionNumber ?? 0 }}</span>
      </div>
      <div class="studio-title-state" aria-live="polite"><span>{{ saveLabel }}</span><span>{{ leaseLabel }}</span></div>
    </header>

    <div class="studio-commandbar" role="toolbar" aria-label="Space Studio 编辑命令">
      <div class="studio-view-switch" role="group" aria-label="2D/3D 模式">
        <button type="button" :aria-pressed="projectionMode === '2d'" :class="{ active: projectionMode === '2d' }" @click="setProjectionMode('2d')">2D</button>
        <button type="button" :aria-pressed="projectionMode === '3d'" :class="{ active: projectionMode === '3d' }" @click="setProjectionMode('3d')">3D</button>
      </div>
      <button type="button" aria-keyshortcuts="V" :aria-pressed="canvasSelectionTool === 'select'" :class="{ active: canvasSelectionTool === 'select' }" @click="selectCanvasTool('select')">选择 V</button>
      <button type="button" aria-keyshortcuts="H" :aria-pressed="canvasSelectionTool === 'pan'" :class="{ active: canvasSelectionTool === 'pan' }" @click="selectCanvasTool('pan')">平移 H</button>
      <button type="button" aria-keyshortcuts="M" :aria-pressed="canvasSelectionTool === 'measure'" :class="{ active: canvasSelectionTool === 'measure' }" @click="selectCanvasTool('measure')">测量 M</button>
      <button
        type="button"
        data-testid="space-redraw-tool"
        aria-keyshortcuts="R"
        :aria-pressed="canvasSelectionTool === 'redraw'"
        :class="{ active: canvasSelectionTool === 'redraw' }"
        :disabled="!redrawSession && !elementRedrawEligibility.eligible"
        :title="elementRedrawEligibility.reason"
        @click="redrawSession ? cancelElementRedraw() : startElementRedraw()"
      >{{ redrawSession ? '取消重画 Esc' : '重画 R' }}</button>
      <button
        v-if="redrawSession"
        type="button"
        data-testid="space-redraw-complete"
        aria-keyshortcuts="Enter"
        :disabled="projectionMode !== '2d' || redrawSession.points.length < 3 || savingElement"
        @click="completeElementRedraw"
      >完成重画 Enter</button>
      <button type="button" aria-keyshortcuts="Control+Z Meta+Z" :disabled="!canUndo || readonlyScene" @click="undoSavedCommand">撤销</button>
      <button type="button" aria-keyshortcuts="Control+Y Meta+Y" :disabled="!canRedo || readonlyScene" @click="redoSavedCommand">重做</button>
      <button type="button" @click="resetCanvasViewport">重置视图</button>
      <button v-if="matchJobId" type="button" @click="openMatchPanel">Excel–CAD 匹配</button>
      <span class="studio-command-spacer" />
      <button type="button" class="issues-command" aria-keyshortcuts="G" @click="inspectorTab = 'issues'; openCadReviewWorkspace()">
        问题 {{ cadReviewWorkspace ? `(${cadReviewWorkspace.summary.openCount})` : '' }}
      </button>
      <button type="button" :disabled="readonlyScene" @click="openValidationWorkflow">运行校验</button>
      <button type="button" class="publish" :disabled="readonlyScene" @click="openPublishWorkflow">校验并发布</button>
      <button type="button" class="help" aria-label="快捷键帮助" aria-keyshortcuts="Shift+/" @click="showShortcutHelp">?</button>
    </div>

    <section class="workspace">
      <SpaceStudioContextPanel
        :version-id="versionId"
        :source-refresh-key="sourceListRefreshKey"
        :parse-status="parseStatus"
        :parse-progress="parseProgress"
        :parse-elapsed="parseElapsed"
        :parse-error="parseError"
        :has-current-cad="hasCurrentCadForExcel"
        :has-underlay="hasUnderlay"
        :calibrated="calibrated"
        :readonly="readonlyScene"
        :underlay-visible="visible"
        :underlay-opacity="opacity"
        :underlay-locked="locked"
        @choose-underlay="chooseFile"
        @calibrate-underlay="beginCalibration"
        @remove-underlay="removeUnderlay"
        @choose-cad="chooseCadFile"
        @open-existing-cad="openExistingCadCatalog"
        @open-excel-cad="openExcelCadWorkflow"
        @download-template="downloadStandardExcelTemplate"
        @open-cad-review="openCadReviewWorkspace"
        @cancel-parse="cancelCadParse"
        @retry-parse="retryCadParse"
        @open-rule-only="openRuleOnlyCreation"
        @create-component="createComponent"
        @underlay-visibility-change="visible = $event"
        @underlay-opacity-change="opacity = $event"
        @underlay-lock-change="locked = $event"
        @source-removed="onSourceRemoved"
      >
        <template #assets>
          <DesignWarehouseTemplatePanel
            :templates="warehouseTemplates"
            :preview="warehouseTemplatePreview"
            :current-floor-code="floor?.floorCode"
            :readonly="readonlyScene || Boolean(unsavedEnvelope) || Boolean(unsavedCodingEnvelope)"
            :loading="warehouseTemplateLoading"
            :busy="savingElement || warehouseTemplateApplying"
            :retry-pending="Boolean(pendingWarehouseTemplateApply)"
            :pending-floor-key="pendingWarehouseTemplateApply?.templateFloorKey"
            :error="warehouseTemplateError"
            :draft-template-preview="draftTemplatePreview"
            :template-creating="draftTemplateCreating"
            :template-create-error="draftTemplateError"
            @preview="previewWarehouseTemplate"
            @apply="applyWarehouseTemplateFloor"
            @preview-draft-template="previewDraftWarehouseTemplate"
            @create-draft-template="createDraftWarehouseTemplate"
          />
          <DesignLayoutCreatePanel
            :zones="activeZones"
            :aisles="activeAisles"
            :readonly="readonlyScene"
            :busy="savingElement"
            :pointer="canvasPointerWorld"
            @create="createLayout"
          />
        </template>
        <template #settings>
          <button type="button" @click="chooseCadReviewArtifact">加载本地 CAD 工件（回退）</button>
          <button type="button" @click="chooseAiReviewArtifact">加载 AI Beta 工件</button>
        </template>
      </SpaceStudioContextPanel>

      <div v-if="compatibilityReason && compatibilityReason !== checkingVersion && !loading && !narrowReadonly" class="lease-recovery" role="status">
        <span>{{ t(compatibilityReason) }}</span>
        <button type="button" data-testid="retry-compatibility" @click="loadScene(true)">重新核对版本</button>
      </div>
      <div v-else-if="leaseState === 'held' && !narrowReadonly && !loading" class="lease-recovery" role="status">
        <strong>当前楼层正由其他会话编辑</strong>
        <span>{{ leaseLabel }}</span>
        <button type="button" @click="checkEditAccess('acquire')">刷新并等待</button>
        <button v-permission="'space:model:lease:takeover'" type="button" class="danger" @click="takeoverEditLease">申请接管</button>
      </div>

    <div v-if="recoveryNotice" role="alert" class="revision-recovery">
      <span>{{ t(recoveryNotice) }}</span>
      <button type="button" :disabled="saveState === 'saving'" @click="master.reload()">重新核对本机记录</button>
    </div>
    <div v-if="(revisionConflict || pendingMaster) && (unsavedEnvelope || unsavedCodingEnvelope)" class="revision-recovery" role="alert">
      <strong v-if="master.verifiedPending.value">{{ t('已核对原命令结果') }}，等待其他页面同步，可稍后再次查回。</strong>
      <strong v-else>{{ pendingMaster?.phase === 'UNREGISTERED' ? '服务端暂未登记此命令' : pendingMaster?.phase === 'UNKNOWN' ? '提交结果待查，保留原命令' : pendingMaster?.phase === 'CONFLICT' ? '编号已用于其他内容' : '提交未完成，输入已保留' }}</strong>
        <span>命令包 {{ unsavedCommandBatchId?.slice(0, 8) }}… 已保留。</span>
      <button v-if="pendingMaster" type="button" :disabled="saveState === 'saving' || (pendingMaster.phase === 'ROLLED_BACK' && editBlocked)" @click="retryUnsavedEnvelope()">{{ pendingMaster.phase === 'ROLLED_BACK' ? '按原编号重试' : '按原编号查回' }}</button>
      <template v-if="pendingMaster?.phase === 'UNREGISTERED'">
        <span v-if="recoveryReason">按当前条件，登记前会被拒绝。{{ currentRefusal(recoveryReason) }}</span>
        <button type="button" :disabled="saveState === 'saving' || editBlocked" @click="retryUnsavedEnvelope(true)">按原编号和原内容重发</button>
        <button type="button" :disabled="saveState === 'saving'" @click="endUnregistered">结束这次未登记的操作</button>
      </template>
      <button v-if="!needsLookup" type="button" :disabled="saveState === 'saving'" @click="refreshAndReplayUnsaved()">刷新并重新预览</button>
        <button type="button" @click="exportRecoveryDraft">导出</button>
      <button v-if="!needsLookup" type="button" class="danger" :disabled="saveState === 'saving'" @click="discardUnsavedEnvelope()">放弃</button>
      </div>
      <details v-if="comparisonInput" class="comparison-input">
        <summary>查看已结束操作的原输入</summary>
        <pre>{{ JSON.stringify(comparisonInput, null, 2) }}</pre>
      </details>

      <div class="projection-surface" :class="`mode-${projectionMode}`">
        <SpaceStudioChecklist
          :imported="hasUnderlay || Boolean(cadReviewWorkspace)"
          :reviewed="Boolean(cadReviewWorkspace) && !cadReviewWorkspaceStale"
          :coded="allLocationsCoded"
          :publish-ready="publishReady"
        />
        <main v-show="projectionMode === '2d'" ref="canvasRef" class="canvas" tabindex="0" aria-label="仓库楼层 2D 建模画布" />
        <DesignScenePreview3D
          v-show="projectionMode === '3d'"
          :scene="designScene"
          :selected-logical-ids="selectedObjects.map((item) => item.logicalId)"
          :view-state="preview3dViewState"
          class="preview3d"
          @select="selectObjects"
          @view-state-change="onPreview3dViewStateChange"
        />
      </div>

      <aside class="studio-inspector" aria-label="检查器">
        <div class="inspector-tabs" role="tablist" aria-label="检查器">
          <button id="space-studio-tab-properties" type="button" role="tab" aria-controls="space-studio-inspector-panel" :tabindex="inspectorTab === 'properties' ? 0 : -1" :aria-selected="inspectorTab === 'properties'" :class="{ active: inspectorTab === 'properties' }" @click="inspectorTab = 'properties'" @keydown="onInspectorTabKeydown">属性</button>
          <button id="space-studio-tab-batch" type="button" role="tab" aria-controls="space-studio-inspector-panel" :tabindex="inspectorTab === 'batch' ? 0 : -1" :aria-selected="inspectorTab === 'batch'" :class="{ active: inspectorTab === 'batch' }" @click="inspectorTab = 'batch'" @keydown="onInspectorTabKeydown">批量</button>
          <button id="space-studio-tab-issues" type="button" role="tab" aria-controls="space-studio-inspector-panel" :tabindex="inspectorTab === 'issues' ? 0 : -1" :aria-selected="inspectorTab === 'issues'" :class="{ active: inspectorTab === 'issues' }" @click="inspectorTab = 'issues'" @keydown="onInspectorTabKeydown">问题</button>
        </div>

        <div
          id="space-studio-inspector-panel"
          class="studio-inspector-panel"
          role="tabpanel"
          :aria-labelledby="`space-studio-tab-${inspectorTab}`"
          tabindex="0"
        >
        <div v-if="inspectorTab === 'batch'" class="batch-inspector">
          <DesignBatchToolsPanel
            :selected-count="selectedEditorObjectCount"
            :selection-bounds="selectionBounds"
            :selected-rack-code="selectedRack?.rackCode"
            :busy="savingElement"
            :readonly="readonlyScene"
            :can-undo="canUndo"
            :can-redo="canRedo"
            :can-merge="Boolean(elementMergeState.plan)"
            :merge-hint="elementMergeState.error"
            :can-split="Boolean(elementSplitState.plan)"
            :split-hint="elementSplitState.error"
            :can-copy="objectCopyState.eligible"
            :copy-hint="objectCopyState.reason"
            @align="alignSelected"
            @distribute="distributeSelected"
            @rotate="rotateSelected"
            @remove="removeSelected"
            @merge="mergeSelectedElements"
            @split="splitSelectedElement"
            @copy="copySelectedObjects"
            @array="generateRackArray"
            @undo="undoSavedCommand"
            @redo="redoSavedCommand"
          />
        <details v-if="previousCoding">
          <summary>上次预览 · 楼层版本 {{ previousCoding.baseFloorRevision }} · 内容版本 {{ previousCoding.baseContentRevision }}</summary>
          <pre style="max-height: 240px; overflow: auto">{{ JSON.stringify(previousCoding.items, null, 2) }}</pre>
        </details>
        <DesignLocationCodingPanel
            :zones="activeZones"
            :preview="locationCodingPreview"
            :busy="locationCodingBusy"
            :readonly="readonlyScene"
            @preview="previewLocationCodes"
            @apply="applyLocationCodes"
          />
        </div>

        <aside v-else-if="calibrationMode" class="calibration-panel">
          <div class="panel-title">{{ t('两点实距标定') }}</div>
          <p class="panel-help">
            {{ t('依次选择 P1 原点、P2 比例点和独立验证点 V。P1/P2 由真实距离、原点和旋转决定，V 只用于检查误差。') }}
          </p>
          <div
            v-for="(point, index) in calibrationPoints"
            :key="index"
            class="calibration-point-row"
            :data-test="`calibration-point-${index + 1}`"
          >
            <strong>{{ ['P1 原点', 'P2 比例点', 'V 验证点'][index] }}</strong>
            <span class="pixel-value">
              {{
                point.pixel
                  ? `px (${point.pixel.x.toFixed(1)}, ${point.pixel.y.toFixed(1)})`
                  : t('等待画布选点')
              }}
            </span>
          </div>

          <fieldset class="calibration-settings">
            <legend>{{ t('两点实距与放置') }}</legend>
            <label>
              <span>{{ t('真实距离') }} mm</span>
              <el-input-number
                v-model="calibrationSettings.distanceMillimeters"
                data-test="calibration-distance"
                :min="1"
                :max="2_147_483_647"
                :precision="0"
                :step="100"
                controls-position="right"
              />
            </label>
            <label>
              <span>{{ t('P1 原点 X') }} mm</span>
              <el-input-number
                v-model="calibrationSettings.originX"
                data-test="calibration-origin-x"
                :min="-2_147_483_648"
                :max="2_147_483_647"
                :precision="0"
                :step="100"
                controls-position="right"
              />
            </label>
            <label>
              <span>{{ t('P1 原点 Y') }} mm</span>
              <el-input-number
                v-model="calibrationSettings.originY"
                data-test="calibration-origin-y"
                :min="-2_147_483_648"
                :max="2_147_483_647"
                :precision="0"
                :step="100"
                controls-position="right"
              />
            </label>
            <label>
              <span>{{ t('旋转') }} °</span>
              <el-input-number
                v-model="calibrationSettings.rotationZ"
                data-test="calibration-rotation"
                :min="0"
                :max="359.9999"
                :precision="4"
                :step="1"
                controls-position="right"
              />
            </label>
          </fieldset>

          <fieldset class="calibration-settings">
            <legend>{{ t('验证点世界坐标') }}</legend>
            <label>
              <span>V X mm</span>
              <el-input-number
                v-model="calibrationSettings.validationWorldX"
                data-test="calibration-validation-x"
                :min="-2_147_483_648"
                :max="2_147_483_647"
                :precision="0"
                :step="100"
                controls-position="right"
              />
            </label>
            <label>
              <span>V Y mm</span>
              <el-input-number
                v-model="calibrationSettings.validationWorldY"
                data-test="calibration-validation-y"
                :min="-2_147_483_648"
                :max="2_147_483_647"
                :precision="0"
                :step="100"
                controls-position="right"
              />
            </label>
          </fieldset>

          <div v-if="calibrationPreview" class="calibration-preview" aria-live="polite">
            <div>
              {{ t('比例') }}:
              {{ calibrationPreview.millimetersPerPixel.toFixed(6) }} mm/px
            </div>
            <div>
              {{ t('原点') }}:
              ({{ calibrationSettings.originX }}, {{ calibrationSettings.originY }}) mm
            </div>
            <div>
              {{ t('旋转') }}: {{ calibrationPreview.rotationZ.toFixed(4) }}°
            </div>
            <div>
              {{ t('验证误差') }}:
              {{ calibrationPreview.validationErrorMillimeters.toFixed(2) }} mm
              / {{ t('允许') }} {{ calibrationPreview.errorThresholdMillimeters.toFixed(2) }} mm
            </div>
            <div
              v-if="!calibrationWithinTolerance"
              class="calibration-preview-warning"
              role="alert"
            >
              {{ t('验证未通过，请重新选点或检查坐标') }}
            </div>
          </div>
          <p v-else class="calibration-issue" aria-live="polite">
            {{ calibrationState.issue }}
          </p>
          <div class="panel-actions">
            <el-button @click="resetCalibrationPoints">{{ t('重选') }}</el-button>
            <el-button @click="cancelCalibration">{{ t('取消') }}</el-button>
            <el-button
              v-permission="'space:model:edit'"
              type="primary"
              :disabled="readonlyScene || !calibrationWithinTolerance"
              :loading="savingCalibration"
              @click="saveCalibration"
            >
              {{ t('验证并保存') }}
            </el-button>
          </div>
        </aside>
      <DesignExcelCadMatchPanel
        v-else-if="inspectorTab === 'issues' && matchPanelVisible && matchJobId"
        :inert="editBlocked"
        :version-id="versionId"
        :job-id="matchJobId"
        :current-content-revision="designScene?.contentRevision"
        :current-floor-revision="floor?.revisionNumber"
        :client-instance-id="clientInstanceId"
        :lease-id="readonlyScene ? undefined : lease?.leaseId"
        @locate="focusExcelCadMatchRow"
        @applied="onExcelCadApplied"
        @close="closeMatchPanel"
      />
      <DesignAiGenerationLauncherPanel
        v-else-if="!readonlyScene && inspectorTab === 'issues' && aiGenerationPanelVisible && designScene?.contentRevision !== undefined"
        :version-id="versionId"
        :current-content-revision="designScene.contentRevision"
        :initial-source-id="aiGenerationSourceId || undefined"
        @close="closeAiGenerationPanel"
        @created="onAiRunCreated"
      />
      <DesignAiProposalDecisionPanel
        v-else-if="!readonlyScene && inspectorTab === 'issues' && aiDecisionPanelVisible && generationRunId"
        :run-id="generationRunId"
        :current-content-revision="designScene?.contentRevision"
        @close="closeAiDecisionPanel"
        @completed="onAiReviewCompleted"
        @applied="onAiProposalsApplied"
        @recovered="onAiRunRecovered"
      />
      <DesignAiProposalReviewPanel
        v-else-if="inspectorTab === 'issues' && aiReviewPanelVisible && aiReviewWorkspace"
        :workspace="aiReviewWorkspace"
        :active-item-id="activeAiReviewItemId"
        :stale="aiReviewWorkspaceStale"
        @select="focusAiReviewItem"
        @close="closeAiReviewPanel"
      />
      <DesignCadIssuePanel
        v-else-if="inspectorTab === 'issues' && cadReviewPanelVisible && cadReviewWorkspace"
        :workspace="cadReviewWorkspace"
        :active-item-id="activeCadReviewItemId"
        :stale="cadReviewWorkspaceStale"
        @select="focusCadReviewItem"
        @apply-changes="applyCadReviewChanges"
        @open-rule-only="openRuleOnlyCreation"
        @close="closeCadReviewPanel"
      />
      <DesignElementPropertiesPanel
        v-else-if="inspectorTab === 'properties' && selectedElement"
        :element="selectedElement"
        :attributes="selectedAttributes"
        :saving="savingElement"
        :readonly="readonlyScene"
        @save="saveElement"
        @remove="removeElement"
      />
      <div v-else-if="inspectorTab === 'properties' && selectedLayoutObject">
        <DesignLayoutPropertiesPanel
          :zone="selectedZone"
          :aisle="selectedAisle"
          :rack="selectedRack"
          :rack-levels="selectedRackLevels"
          :zones="activeZones"
          :aisles="activeAisles"
          :busy="savingElement"
          :readonly="readonlyScene"
          @save-zone="(payload) => updateLayout('UpdateZone', payload)"
          @save-aisle="(payload) => updateLayout('UpdateAisle', payload)"
          @save-rack="(payload) => updateLayout('UpdateRack', payload)"
          @remove="removeLayout"
        />
        <DesignWmsAdoptionPanel
          v-if="selectedRack"
          :version-id="versionId"
          :floor-logical-id="floorLogicalId"
          :scene="designScene"
          :selected-rack="selectedRack"
          :readonly="readonlyScene"
          @changed="loadScene"
        />
      </div>
      <DesignWmsAdoptionPanel
        v-else-if="inspectorTab === 'properties'"
        :version-id="versionId"
        :floor-logical-id="floorLogicalId"
        :scene="designScene"
        :selected-rack="selectedRack"
        :readonly="readonlyScene"
        @changed="loadScene"
      />
        <div v-else class="studio-inspector-empty">
          {{ inspectorTab === 'issues' ? '当前没有已加载的问题工件。' : '选择对象后可进行批量编辑。' }}
        </div>
        </div>
      </aside>
    </section>

    <footer class="studio-statusbar" role="contentinfo" aria-label="Space Studio 状态栏">
      <span>{{ pointerCoordinates }}</span>
      <span>比例 {{ canvasZoomPercent }}%</span>
      <span>选择 {{ selectedObjects.length }}</span>
      <span v-if="measurementText">{{ measurementText }}</span>
      <span v-if="redrawStatus" class="pending" aria-live="polite">{{ redrawStatus }}</span>
      <span>{{ saveLabel }}</span>
      <span :class="{ blocking: readonlyScene }">{{ leaseLabel }}</span>
      <span v-if="cadReviewWorkspace">阻断 {{ cadReviewWorkspace.summary.openBlockingCount }}</span>
      <span class="studio-status-spacer" />
      <button v-if="unsavedEnvelope || unsavedCodingEnvelope" type="button" @click="exportRecoveryDraft">导出恢复草稿</button>
      <span>WebGL2 · 本地草稿场景</span>
    </footer>

    <input
      ref="fileInputRef"
      type="file"
      accept=".pdf,.png,.jpg,.jpeg,application/pdf,image/png,image/jpeg"
      hidden
      @change="onFileSelected"
    />
    <input
      ref="cadFileInputRef"
      type="file"
      accept=".dwg,.dxf,application/acad,application/dxf,application/vnd.autocad.dwg,application/vnd.autocad.dxf"
      hidden
      @change="onCadFileSelected"
    />
    <input
      ref="cadReviewFileInputRef"
      type="file"
      accept=".json,application/json"
      hidden
      @change="onCadReviewArtifactSelected"
    />
    <input
      ref="aiReviewFileInputRef"
      type="file"
      accept=".json,application/json"
      hidden
      @change="onAiReviewArtifactSelected"
    />
    <DesignCadStartWizard
      v-if="!readonlyScene && cadWizardVisible && cadSourceId && floorLogicalId && designScene?.siteId"
      :site-id="designScene.siteId"
      :version-id="versionId"
      :source-id="cadSourceId"
      :floor-logical-id="floorLogicalId"
      @close="cadWizardVisible = false"
      @started="onCadParseStarted"
    />
    <DesignCadReviewCandidatePicker
      v-if="cadCandidatePickerVisible && versionId && floorLogicalId"
      :version-id="versionId"
      :floor-logical-id="floorLogicalId"
      :readonly="readonlyScene"
      @close="cadCandidatePickerVisible = false"
      @select="selectExistingCadReview"
      @reparse="reparseExistingCad"
    />
    <DesignExcelCadStartWizard
      v-if="!readonlyScene && excelCadWizardVisible && hasCurrentCadForExcel && designScene?.contentRevision !== undefined"
      :version-id="versionId"
      :floor-logical-id="floorLogicalId"
      :cad-source-id="cadSourceId"
      :cad-parse-job-id="cadParseJobId"
      :current-content-revision="designScene.contentRevision"
      :initial-excel-source-id="excelSourceId || undefined"
      :initial-preflight-job-id="excelPreflightJobId || undefined"
      @close="excelCadWizardVisible = false"
      @source-uploaded="onExcelSourceUploaded"
      @preflight-started="onExcelPreflightStarted"
      @started="onExcelCadMatchStarted"
    />
  </div>
</template>

<style scoped>
.space-studio {
  --space-studio-bg:#0b1220;
  --space-studio-panel:#111a2b;
  --space-studio-panel-raised:#172236;
  --space-studio-rail:#0d1626;
  --space-studio-border:#2a3950;
  --space-studio-text:#f4f7fb;
  --space-studio-muted:#aebbd0;
  --space-studio-accent:#18c2c9;
  --space-studio-success:#45d391;
  --space-studio-warning:#ffbf5b;
  --space-studio-blocking:#ff6b76;
  --space-studio-focus:#8cebf0;
  display:flex;
  flex-direction:column;
  height:100vh;
  min-width:0;
  color:var(--space-studio-text);
  background:var(--space-studio-bg);
  font-size:16px;
}
.studio-titlebar { box-sizing:border-box; display:grid; grid-template-columns:220px 1fr auto; align-items:center; height:44px; min-height:44px; padding:0 14px; border-bottom:1px solid var(--space-studio-border); background:#0d1626; font-size:14px; }
.studio-brand { color:var(--space-studio-accent); font-weight:800; letter-spacing:.04em; }
.studio-brand span { margin-left:8px; color:var(--space-studio-text); font-weight:650; }
.studio-titlebar span { color:var(--space-studio-muted); }
.studio-title-state { display:flex; gap:18px; font-size:13px; }
.studio-commandbar { box-sizing:border-box; display:flex; align-items:center; gap:8px; height:60px; min-height:60px; padding:8px 12px; border-bottom:1px solid var(--space-studio-border); background:var(--space-studio-panel); }
.studio-commandbar button,.studio-view-switch button,.inspector-tabs button,.studio-statusbar button { min-width:44px; min-height:44px; padding:0 12px; border:1px solid var(--space-studio-border); border-radius:6px; color:var(--space-studio-text); background:var(--space-studio-panel-raised); cursor:pointer; }
.studio-commandbar button:focus-visible,.studio-view-switch button:focus-visible,.inspector-tabs button:focus-visible,.studio-statusbar button:focus-visible { outline:3px solid var(--space-studio-focus); outline-offset:2px; }
.space-studio :deep(button:focus-visible),.space-studio :deep(input:focus-visible),.space-studio :deep(select:focus-visible),.space-studio :deep(textarea:focus-visible),.canvas:focus-visible,.studio-inspector-panel:focus-visible { outline:3px solid var(--space-studio-focus); outline-offset:2px; }
.studio-commandbar button:disabled,.studio-context :deep(button:disabled) { cursor:not-allowed; opacity:.45; }
.studio-view-switch { display:flex; }
.studio-view-switch button { border-radius:0; }
.studio-view-switch button:first-child { border-radius:6px 0 0 6px; }
.studio-view-switch button:last-child { border-radius:0 6px 6px 0; }
.studio-view-switch button.active { border-color:var(--space-studio-accent); color:#062f33; background:var(--space-studio-accent); font-weight:750; }
.studio-command-spacer,.studio-status-spacer { flex:1; }
.studio-commandbar button.publish { border-color:var(--space-studio-accent); color:#062f33; background:var(--space-studio-accent); font-weight:750; }
.studio-commandbar button.help { padding:0; border-radius:50%; font-weight:800; }

.canvas {
  width: 100%;
  height: 100%;
  min-height: 0;
  overflow: hidden;
  background:
    linear-gradient(90deg, rgba(100, 116, 139, 0.08) 1px, transparent 1px),
    linear-gradient(rgba(100, 116, 139, 0.08) 1px, transparent 1px),
    #111827;
  background-size: 20px 20px;
}

.projection-surface {
  position:relative;
  display: grid;
  min-width: 0;
  min-height: 0;
  flex: 1;
  grid-template-columns: minmax(0, 1fr);
}

.preview3d {
  min-width: 0;
  min-height: 0;
}

.workspace {
  display:grid;
  grid-template-columns:296px minmax(0,1fr) 324px;
  flex: 1;
  min-height: 0;
}

.studio-inspector { min-width:0; overflow:auto; border-left:1px solid var(--space-studio-border); background:var(--space-studio-panel); }
.inspector-tabs { position:sticky; top:0; z-index:4; display:grid; grid-template-columns:repeat(3,1fr); padding:8px; border-bottom:1px solid var(--space-studio-border); background:var(--space-studio-panel); }
.inspector-tabs button { border-radius:0; font-size:14px; }
.inspector-tabs button.active { border-bottom-color:var(--space-studio-accent); color:var(--space-studio-accent); }
.studio-inspector-empty { padding:24px 16px; color:var(--space-studio-muted); font-size:14px; line-height:1.6; }
.studio-inspector :deep(.cad-review-panel),
.studio-inspector :deep(.match-panel),
.studio-inspector :deep(.ai-review-panel),
.studio-inspector :deep(.decision-panel),
.studio-inspector :deep(.properties-panel),
.studio-inspector :deep(.element-properties),
.studio-inspector :deep(.wms-panel),
.studio-inspector :deep(.generation-launcher) {
  box-sizing:border-box;
  width:100%;
  min-width:0;
  max-width:100%;
}

.lease-recovery {
  position:fixed;
  z-index:20;
  right:340px;
  top:112px;
  display:grid;
  grid-template-columns:auto auto;
  gap:8px 12px;
  align-items:center;
  max-width:520px;
  padding:12px;
  border:1px solid var(--space-studio-warning);
  border-radius:8px;
  color:var(--space-studio-text);
  background:#2b2112;
  box-shadow:0 12px 32px rgba(0,0,0,.35);
}
.lease-recovery strong,.lease-recovery span { grid-column:1 / -1; }
.lease-recovery button { min-height:44px; border:1px solid var(--space-studio-border); border-radius:6px; color:var(--space-studio-text); background:var(--space-studio-panel-raised); }
.lease-recovery button.danger { border-color:var(--space-studio-blocking); }
.revision-recovery {
  position:absolute;
  z-index:19;
  top:112px;
  left:308px;
  right:336px;
  display:flex;
  flex-wrap:wrap;
  align-items:center;
  gap:10px;
  padding:10px 12px;
  border:1px solid var(--space-studio-blocking);
  color:var(--space-studio-text);
  background:#321a24;
  box-shadow:0 12px 32px rgba(0,0,0,.35);
}
.revision-recovery span { color:var(--space-studio-muted); }
.revision-recovery button { min-height:44px; border:1px solid var(--space-studio-border); border-radius:6px; color:var(--space-studio-text); background:var(--space-studio-panel-raised); }
.revision-recovery button.danger { border-color:var(--space-studio-blocking); }
.comparison-input { position:absolute; z-index:18; bottom:36px; left:12px; max-width:90%; padding:8px; background:var(--space-studio-panel-raised); }
.comparison-input pre { max-height:35vh; overflow:auto; white-space:pre-wrap; overflow-wrap:anywhere; }

.calibration-panel {
  box-sizing:border-box;
  width:100%;
  padding: 16px;
  overflow: auto;
  color:var(--space-studio-text);
  background:var(--space-studio-panel);
}

.panel-title {
  font-size: 16px;
  font-weight: 650;
}

.panel-help,
.pixel-value {
  color:var(--space-studio-muted);
  font-size:14px;
}

.calibration-point-row {
  display: grid;
  gap: 8px;
  margin-top: 16px;
  padding-top: 12px;
  border-top: 1px solid var(--space-studio-border);
}

.calibration-settings {
  margin-top: 16px;
  padding: 10px 12px;
  border: 1px solid var(--space-studio-border);
  border-radius: 6px;
}

.calibration-settings legend {
  padding: 0 5px;
  font-size: 14px;
  font-weight: 650;
}

.calibration-settings label {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  min-height: 52px;
  font-size: 14px;
}

.calibration-settings :deep(.el-input-number) {
  width: 142px;
}

.calibration-settings :deep(.el-input__wrapper) {
  min-height: 44px;
}

.calibration-preview {
  margin-top: 16px;
  padding: 12px;
  color:var(--space-studio-text);
  background:var(--space-studio-panel-raised);
  border-radius: 6px;
  font-size:14px;
}

.calibration-issue {
  margin: 16px 0 0;
  color: var(--space-studio-warning);
  font-size: 14px;
  line-height: 1.5;
}

.calibration-preview-warning {
  color: var(--space-studio-blocking);
  font-weight: 700;
}

.panel-actions {
  display: flex;
  justify-content: flex-end;
  gap: 8px;
  margin-top: 16px;
}

.studio-statusbar { box-sizing:border-box; display:flex; align-items:center; gap:16px; height:30px; min-height:30px; padding:0 10px; border-top:1px solid var(--space-studio-border); color:var(--space-studio-muted); background:#0d1626; font-size:13px; }
.studio-statusbar .blocking { color:var(--space-studio-blocking); }
.studio-statusbar button { position:relative; min-height:24px; height:24px; padding:0 8px; font-size:13px; }
.studio-statusbar button::after { position:absolute; inset:-10px 0; content:""; }
@media (max-width:1279px) {
  .workspace { grid-template-columns:minmax(0,1fr) 280px; }
  .studio-context,.studio-checklist,.studio-statusbar { display:none; }
  .studio-commandbar > button:not(.issues-command),.studio-commandbar .studio-command-spacer { display:none; }
  .studio-view-switch button:first-child { display:none; }
  .studio-view-switch button:last-child { border-radius:6px; pointer-events:none; }
  .studio-title-state span:first-child { display:none; }
  .studio-inspector .inspector-tabs button:not(:last-child) { display:none; }
  .studio-inspector .inspector-tabs { grid-template-columns:1fr; }
}
</style>
