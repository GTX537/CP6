<template>
  <main class="iterations" :aria-busy="busy">
    <header><div><h1>工程项目与迭代</h1><p>固定需求输入，安排任务并核对交付。工作进度不代表验证通过、里程碑完成或迭代关闭。</p></div><button :disabled="busy" @click="reload">刷新</button></header>
    <p v-if="error" role="alert">{{ error }}</p><p v-if="notice" role="status">{{ notice }}</p>
    <section v-if="pending"><p>上次保存结果尚未确认。</p><button :disabled="busy" @click="recover(false)">查询原操作</button><button :disabled="busy" @click="recover(true)">结束未提交操作</button></section>
    <section><header><h2>项目目录</h2><button v-if="can('add')" :disabled="locked" @click="newProject">新建项目</button></header>
      <form @submit.prevent="list(1)"><label>项目名称<input v-model="search" aria-label="项目搜索" maxlength="256" /></label><button :disabled="busy || !can('query')">搜索</button></form>
      <table><thead><tr><th>编号 / 名称</th><th>状态</th><th>操作</th></tr></thead><tbody><tr v-for="row in rows" :key="row.reference.id"><td>{{ row.body.number }} / {{ row.body.name }}</td><td>{{ label(row.body.project?.state || '') }}</td><td><button :disabled="locked" @click="open(row.reference.id)">打开项目</button></td></tr></tbody></table>
      <p v-if="!rows.length">当前范围没有项目。</p><button :disabled="busy || page === 1" @click="list(page - 1)">上一页</button><span>第 {{ page }} 页</span><button :disabled="busy || rows.length < 20" @click="list(page + 1)">下一页</button>
    </section>
    <section v-if="project"><header><h2>{{ project.body.name }} 的迭代</h2><button v-if="can('add') && project.body.project?.state === 'ACTIVE' && project.body.project.definition.ownerId === scope?.actorId" :disabled="locked || readOnlySnapshot(project)" @click="newIteration">新建迭代</button></header>
      <button :disabled="locked" @click="open(project.reference.id)">编辑项目</button><button :disabled="busy" @click="children(1)">刷新迭代</button>
      <table><thead><tr><th>编号 / 名称</th><th>阶段</th><th>暂停状态</th><th>操作</th></tr></thead><tbody><tr v-for="row in iterations" :key="row.reference.id"><td>{{ row.body.number }} / {{ row.body.name }} <span v-if="row.missing.includes('ENGINEERING_PRODUCT_REQUIRED')">{{ label('ENGINEERING_PRODUCT_REQUIRED') }}</span></td><td>{{ label(row.body.iteration?.stage || '') }}</td><td>{{ label(row.body.iteration?.holdState || '') }}</td><td><button :disabled="locked" @click="open(row.reference.id)">打开迭代</button></td></tr></tbody></table>
      <button :disabled="busy || childPage === 1" @click="children(childPage - 1)">上一页迭代</button><button :disabled="busy || iterations.length < 20" @click="children(childPage + 1)">下一页迭代</button>
    </section>
    <section v-if="current || projectDraft || plan"><h2>{{ current ? `${current.body.number} · 版本 ${current.reference.version}` : projectDraft ? '新项目' : '新迭代' }}</h2>
      <ul><li v-for="item in current?.missing || []" :key="item">{{ label(item) }}</li></ul>
      <label>本次操作原因<textarea v-model="reason" aria-label="操作原因" maxlength="8000" :disabled="editorLocked" /></label>
      <div v-if="projectDraft || plan || taskDraft" class="lookup"><label>查找成员<input v-model="memberSearch" aria-label="成员搜索" maxlength="256" /></label><button :disabled="busy" @click="findMembers">查找成员</button><p>当前选定成员会保留；搜索不会替换已有成员。</p></div>
      <form v-if="projectDraft" @submit.prevent="saveProject"><fieldset :disabled="editorLocked || !(current ? can('edit') && (current.body.project?.definition.ownerId ?? current.authorId) === scope?.actorId : can('add'))">
        <div class="grid"><label>项目名称<input v-model="projectDraft.name" aria-label="项目名称" maxlength="512" required /></label>
          <label>负责人<select v-model="projectDraft.ownerId" aria-label="项目负责人"><option v-if="!current || current.body.project?.state === 'DRAFT'" :value="null">待指定</option><option v-for="id in projectDraft.members" :key="id" :value="id">{{ memberName(id) }}</option></select></label>
          <label v-if="creation">所属部门<select v-model="department" aria-label="所属部门" :required="!creation.allowsUnbound"><option value="">{{ creation.allowsUnbound ? '不绑定部门' : '请选择授权部门' }}</option><option v-for="d in creation.departments" :key="d.id" :value="d.id">{{ d.name }}</option></select></label>
          <label>计划开始<input v-model="projectDraft.startDate" type="date" aria-label="项目开始" /></label><label>计划结束<input v-model="projectDraft.endDate" type="date" aria-label="项目结束" /></label></div>
        <label>项目目标<textarea v-model="projectDraft.objective" aria-label="项目目标" maxlength="8000" /></label>
        <label>添加成员<select v-model="memberChoice" aria-label="添加成员"><option value="">请选择</option><option v-for="m in members" :key="m.id" :value="m.id">{{ m.name }}</option></select></label><button type="button" :disabled="!memberChoice" @click="addMember">加入项目</button>
        <ul><li v-for="id in projectDraft.members" :key="id">{{ memberName(id) }} <button type="button" :disabled="id === projectDraft.ownerId" @click="projectDraft.members = projectDraft.members.filter(x => x !== id)">移除成员</button></li></ul>
        <template v-if="reads('site')">
          <label>查找场地<input v-model="siteSearch" aria-label="场地搜索" maxlength="100" /></label><button type="button" @click="findSites">查找场地</button><label>准确场地<select v-model="projectDraft.site" aria-label="准确场地"><option :value="null">尚未选择</option><option v-for="s in siteOptions" :key="`${s.reference.id}:${s.reference.version}`" :value="s.reference">{{ s.name || s.code }} · {{ s.reference.version }}</option></select></label>
        </template>
        <template v-if="reads('product')">
          <label>查找工程产品<input v-model="productSearch" aria-label="产品搜索" maxlength="100" /></label><button type="button" @click="findProducts">查找工程产品</button><label>准确工程产品<select v-model="projectDraft.product" aria-label="准确工程产品"><option :value="null">尚未确定</option><option v-for="p in productOptions" :key="`${p.reference.id}:${p.reference.version}`" :value="p.reference">{{ p.product.name }} · {{ p.reference.version }}</option></select></label>
        </template>
        <h3>里程碑与判据</h3><article v-for="(m, i) in projectDraft.milestones" :key="m.id"><label>名称<input v-model="m.name" :aria-label="`里程碑名称 ${i + 1}`" required /></label><label>验收判据<textarea v-model="m.criterion" :aria-label="`里程碑判据 ${i + 1}`" required /></label><label>计划日期<input v-model="m.dueDate" type="date" :aria-label="`里程碑日期 ${i + 1}`" required /></label><button type="button" @click="projectDraft.milestones.splice(i, 1)">移除此里程碑</button></article>
        <button type="button" @click="projectDraft.milestones.push({ id: cryptoId(), name: '', criterion: '', dueDate: '' })">添加里程碑</button><button>保存项目</button>
        <button v-if="current?.body.project?.state === 'DRAFT'" type="button" @click="command('ACTIVATE_PROJECT')">激活已保存项目</button>
      </fieldset></form>
      <form v-if="plan" @submit.prevent="savePlan"><fieldset :disabled="editorLocked || work?.holdState === 'HELD' || (current ? !can('edit') : !can('add'))"><div class="grid">
        <label>迭代名称<input v-model="plan.name" aria-label="迭代名称" maxlength="512" required /></label><label>迭代负责人<select v-model="plan.ownerId" aria-label="迭代负责人"><option v-for="id in projectMembers" :key="id" :value="id">{{ memberName(id) }}</option></select></label>
        <label>开始日期<input v-model="plan.startDate" type="date" aria-label="迭代开始" required /></label><label>结束日期<input v-model="plan.endDate" type="date" aria-label="迭代结束" required /></label></div>
        <label>迭代目标<textarea v-model="plan.goal" aria-label="迭代目标" maxlength="8000" required /></label>
        <template v-if="!current"><label>起源<select v-model="origin" aria-label="迭代起源"><option value="NEW_PRODUCT">新产品</option><option value="CHANGE">改型（需批准 ECO 与父基线）</option><option value="LEGACY_REVIEW">历史复核（需历史来源核验）</option></select></label><label v-if="origin === 'NEW_PRODUCT'">无父基线原因<textarea v-model="noParentReason" aria-label="无父基线原因" required /></label><template v-else-if="origin === 'LEGACY_REVIEW' && reads('legacy')">
          <label>历史来源编号<input v-model="legacyId" aria-label="历史来源编号" @input="legacy = null" /></label>
          <button type="button" :disabled="!legacyId" @click="chooseLegacy">核对历史原件</button>
          <p v-if="legacy">来源 {{ legacy.original.registration.sourceRecordRef }} · 版本 {{ legacy.reference.version }} · 缺证项 {{ legacy.original.registration.evidenceGaps.join('、') }}</p>
        </template><p v-else-if="origin === 'CHANGE'">改型需要经批准的 ECO 与准确父基线，当前无法创建。</p></template>
        <button :disabled="!current && (!originReady || !selectedSet)">{{ current ? '保存迭代计划' : '创建迭代' }}</button>
      </fieldset></form>
      <section v-if="plan && reads('sets')"><h3>准确需求输入</h3><p v-if="work">输入版本 {{ work.inputVersion }} · 计划版本 {{ work.planVersion }} · {{ label(current?.sourceDrift || '') }}</p>
        <p v-if="work">当前采用需求集版本 {{ work.input.proof.requirementSet.version }}，采用时间 {{ work.input.adoptedAt }}。</p>
        <label>查找需求集<input v-model="setSearch" aria-label="需求集搜索" maxlength="256" /></label><button :disabled="busy" @click="findSets(1)">查找需求集</button><button :disabled="busy || setPage === 1" @click="findSets(setPage - 1)">上一页需求集</button><button :disabled="busy || setChoices.length < 20" @click="findSets(setPage + 1)">下一页需求集</button>
        <label>需求集<select v-model="setId" aria-label="需求集"><option value="">请选择</option><option v-for="s in setChoices" :key="s.reference.id" :value="s.reference.id">{{ s.body.name }} · 当前版本 {{ s.reference.version }}</option></select></label><label>准确版本（可留空读取当前版本）<input v-model="setVersion" aria-label="需求集版本" pattern="[1-9][0-9]*" /></label><button :disabled="busy || !setId" @click="chooseSet">核对并选取需求集</button>
        <p v-if="selectedSet">选中：{{ selectedSet.body.name }} · 版本 {{ selectedSet.reference.version }} · {{ selectedSet.state === 'APPROVED' ? '该版本已批准' : '尚未批准' }}</p>
        <button v-if="work && can('edit')" :disabled="editorLocked || !selectedSet || work.holdState === 'HELD'" @click="replaceInputs">显式替换已采用输入</button>
        <details v-if="work"><summary>查看已采用的原始需求集</summary><pre>{{ work.input.requirementSetOriginal }}</pre></details>
      </section>
      <section v-if="work"><h3>迭代执行</h3><p>{{ label(work.stage) }} · {{ label(work.holdState) }} · 工作进度 {{ current?.progress?.percent == null ? '—' : `${current.progress.percent}%` }}</p>
        <p>技术验证 {{ verificationText[current?.verification?.state ?? 'UNKNOWN'] }}</p>
        <a v-if="!rowReadOnly" :href="`/plm/engineering-iteration/${encodeURIComponent(current!.reference.id)}/candidates`">查看候选方案</a>
        <button v-if="!rowReadOnly" :disabled="busy" @click="reviewOpen = !reviewOpen">{{ reviewOpen ? '收起迭代送审' : '查看迭代送审' }}</button>
        <IterationReviewPanel v-if="reviewOpen && current && scope && !rowReadOnly" :iteration="current" :scope="scope" :disabled="busy || !!pending" @changed="refreshReviewIteration" />
        <button v-if="can('start') && work.stage === 'PLANNED'" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('START')">启动迭代</button><button v-if="can('hold') && work.holdState === 'NORMAL'" :disabled="editorLocked" @click="command('HOLD')">暂停迭代</button><button v-if="can('resume') && work.holdState === 'HELD'" :disabled="editorLocked" @click="command('RESUME')">核对来源并恢复</button>
        <h3>计划任务</h3><button v-if="can('edit')" :disabled="editorLocked || work.holdState === 'HELD'" @click="newTask">添加计划任务</button>
        <article v-for="task in work.tasks" :key="task.plan.id"><h4>{{ task.plan.title }}</h4><p>{{ label(task.state) }} · 权重 {{ task.plan.weight }} · 负责人 {{ memberName(task.plan.ownerId) }} · 确认者 {{ memberName(task.plan.confirmerId) }}</p><p>判据：{{ task.plan.acceptance }}</p><p v-if="task.confirmedAt">已由 {{ memberName(task.confirmedBy || '') }} 于 {{ task.confirmedAt }} 确认。</p>
          <ul><li v-for="d in task.deliverables" :key="d.id">文档 {{ d.id }} · 准确版本 {{ d.version }}</li></ul>
          <button v-if="task.deliverables.length && reads('documents')" :disabled="busy" @click="inspectDeliverables(task.deliverables)">查看准确交付物</button>
          <template v-if="['TODO', 'IN_PROGRESS', 'BLOCKED'].includes(task.state)"><button v-if="can('edit')" :disabled="editorLocked || work.holdState === 'HELD'" @click="taskDraft = copy(task.plan)">编辑任务计划</button><button v-if="can('edit')" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('CANCEL_TASK', { taskId: task.plan.id })">取消计划任务</button>
            <template v-if="task.plan.ownerId === scope?.actorId && work.stage === 'IN_DESIGN'"><button v-if="can('edit')" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('START_TASK', { taskId: task.plan.id })">开始任务</button><button v-if="can('edit')" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('BLOCK_TASK', { taskId: task.plan.id })">标记阻塞</button><button v-if="can('task-submit') && reads('documents')" :disabled="editorLocked || work.holdState === 'HELD'" @click="submitTaskId = task.plan.id; deliverables = []">选择交付物</button></template>
          </template><button v-if="can('task-confirm') && task.state === 'SUBMITTED' && task.plan.confirmerId === scope?.actorId" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('CONFIRM_TASK', { taskId: task.plan.id })">核对交付物并确认</button>
          <button v-if="can('task-confirm') && task.state === 'SUBMITTED' && task.plan.confirmerId === scope?.actorId" :disabled="editorLocked || work.holdState === 'HELD'" @click="command('RETURN_TASK', { taskId: task.plan.id })">退回补充交付</button>
        </article>
        <section v-if="reviewDocuments.length && reads('documents')"><h4>准确交付原件</h4><article v-for="d in reviewDocuments" :key="d.reference.id"><h5>{{ d.body.name }} · 版本 {{ d.reference.version }}</h5><p>来源：{{ d.body.source.ownerName }} / {{ d.body.source.organization }} / {{ d.body.source.sourceVersion }}</p><p>来源依据：{{ d.body.source.acquisitionBasis }}</p><ul><li v-for="content in d.body.contents" :key="content.occurrenceId">{{ d.contentStatus.find(x => x.occurrenceId === content.occurrenceId)?.fileName }} · {{ content.language }} <button :disabled="busy" @click="download(d, content.occurrenceId)">下载准确原件</button></li></ul></article></section>
        <form v-if="taskDraft" @submit.prevent="saveTask"><fieldset :disabled="editorLocked || work.holdState === 'HELD'"><label>任务标题<input v-model="taskDraft.title" aria-label="任务标题" required /></label><label>负责人<select v-model="taskDraft.ownerId" aria-label="任务负责人"><option v-for="id in projectMembers" :key="id" :value="id">{{ memberName(id) }}</option></select></label><label>独立确认者<select v-model="taskDraft.confirmerId" aria-label="任务确认者"><option value="">请选择另一位成员</option><option v-for="id in projectMembers.filter(x => x !== taskDraft?.ownerId)" :key="id" :value="id">{{ memberName(id) }}</option></select></label><label>明确权重<input v-model="taskDraft.weight" aria-label="任务权重" inputmode="decimal" required /></label><label>截止日期<input v-model="taskDraft.dueDate" aria-label="任务截止" type="date" required /></label><label>交付判据<textarea v-model="taskDraft.acceptance" aria-label="任务判据" required /></label><button>保存任务计划</button></fieldset></form>
        <section v-if="submitTaskId && reads('documents')"><h4>选取准确文档交付物</h4><label>查找文档<input v-model="documentSearch" aria-label="文档搜索" maxlength="256" /></label><button :disabled="busy" @click="findDocuments(1)">查找文档</button><button :disabled="busy || documentPage === 1" @click="findDocuments(documentPage - 1)">上一页文档</button><button :disabled="busy || documentChoices.length < 20" @click="findDocuments(documentPage + 1)">下一页文档</button>
          <label>文档<select v-model="documentId" aria-label="交付文档"><option value="">请选择</option><option v-for="d in documentChoices" :key="d.reference.id" :value="d.reference.id">{{ d.body.name }} · {{ d.reference.version }}</option></select></label><button :disabled="busy || !documentId" @click="chooseDocument">核对并加入交付物</button><ul><li v-for="d in deliverables" :key="d.id">{{ d.id }} · {{ d.version }} <button :disabled="busy" @click="deliverables = deliverables.filter(x => x.id !== d.id)">移除此交付物</button></li></ul>
          <button :disabled="editorLocked || !deliverables.length || work.holdState === 'HELD'" @click="submitTask">提交任务交付</button><p>没有交付物时需另有批准豁免；当前入口不签发该豁免。</p>
        </section>
      </section>
      <RequirementImpactPanel v-if="current?.body.iteration && scope && reads('sets')" :key="current.reference.id + ':' + current.reference.version" :iteration="impact" :difference="impactDifference" :disabled="busy || !!pending" :can-write="!rowReadOnly && can('impact-assess')" @load="loadImpact" @difference="showImpactDifference" @assess="assessImpact" />
      <details v-if="current"><summary>历史原件</summary><label>版本<input v-model="historyVersion" aria-label="历史版本" pattern="[1-9][0-9]*" /></label><button :disabled="busy" @click="readHistory">读取历史原件</button><pre v-if="history">{{ history.originalJson }}</pre></details>
    </section>
  </main>
</template>
<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import RequirementImpactPanel from './RequirementImpactPanel.vue'
import { requirementImpactApi, type IterationImpactContext, type ImpactConsumer, type ImpactDecision, type SuccessorDifference } from '@/api/plm/requirementImpact'
const impact = ref<IterationImpactContext | null>(null), impactDifference = ref<SuccessorDifference | null>(null)
function requireImpactSources<T extends IterationImpactContext | SuccessorDifference>(value: T, root: string): T {
  if (reads('sets') && canReadSource(value.requiredReadActions, root)) return value
  impact.value = null
  impactDifference.value = null
  throw new Error('当前无权读取本次影响结果的准确来源。')
}
async function refreshImpact(id: string, check: () => void) {
  impact.value = null
  impactDifference.value = null
  const value = response(await requirementImpactApi.iteration(id))
  check()
  impact.value = requireImpactSources(value, 'plm-engineering-iteration:query')
}
async function loadImpact() {
  await run(async check => {
    if (current.value) await refreshImpact(current.value.reference.id, check)
  }, () => reads('sets'))
}
async function showImpactDifference(row: ImpactConsumer) {
  await run(async check => {
    if (!row.case || !impact.value) return
    requireImpactSources(impact.value, 'plm-engineering-iteration:query')
    impactDifference.value = null
    const value = response(await requirementImpactApi.difference(row.case.candidate.id, row.case.adopted.version, row.case.candidate.version))
    check()
    requireImpactSources(impact.value, 'plm-engineering-iteration:query')
    impactDifference.value = requireImpactSources(value, 'plm-requirement-set:query')
  }, () => reads('sets'))
}
async function assessImpact(row: ImpactConsumer, decision: ImpactDecision, reason: string) {
  await run(async check => {
    if (!scope.value || !impact.value || !row.case || pending.value || rowReadOnly.value) return
    const context = requireImpactSources(impact.value, 'plm-engineering-iteration:query'), selected = row.case
    const result = await saveCurrentRow(scope.value, context.iteration.id, check, operationId =>
      requirementImpactApi.assess({ operationId, caseId: selected.id, iteration: context.iteration,
        expectedAssessmentId: selected.assessment?.id ?? null, decision, reason }))
    check()
    if (result.result) {
      await refreshImpact(context.iteration.id, check)
      notice.value = '已登记影响评估。当前需求输入保持原准确版本。'
    }
  }, () => reads('sets') && can('impact-assess'))
}

import IterationReviewPanel from './IterationReviewPanel.vue'
import { revisionApi, type LegacyReference } from '@/api/plm/engineeringRevisions'
import { usePermissionStore } from '@/stores/permission'
import { AUTH_EVENT, identityStamp, requireIdentity } from '@/auth/identity'
import { authenticationCanRead } from '@/auth/browserAuthentication'
import { engineeringApi, type EngineeringCreation, type EngineeringEnvelope, type EngineeringReference, type EngineeringVersion, type SourceChoice } from '@/api/plm/engineeringProducts'
import { requirementSetApi, type RequirementSetSnapshot } from '@/api/plm/requirementSet'
import { documentApi, type DocumentSnapshot } from '@/api/plm/controlledDocument'
import { engineeringIterationApi as api, iterationLabel as label, type EngineeringIterationScope, type EngineeringIterationSnapshot, type EngineeringIterationCommand, type EngineeringIterationResult, type IterationProjectInput, type IterationPlan, type IterationTaskPlan } from '@/api/plm/engineeringIteration'
import { engineeringIterationResponse as response, pendingEngineeringIteration, saveEngineeringIteration, resolveEngineeringIteration, type PendingEngineeringIteration } from '@/auth/engineeringIterationRecovery'
const permission = usePermissionStore(), can = (action: string) => permission.loaded && permission.has(`plm-engineering-iteration:${action}`)
const sourceActions = {
  site: ['space-site:query'],
  product: ['plm-engineering-product:query'],
  sets: ['plm-requirement-set:query', 'plm-engineering-requirement:query'],
  documents: ['plm-controlled-document:query', 'file-content:query', 'plm-engineering-revision:query', 'plm-engineering-product:query'],
  legacy: ['plm-engineering-revision:query', 'plm-engineering-product:query'],
}
const reads = (kind: keyof typeof sourceActions) => can('query') && sourceActions[kind].every(key => permission.has(key))
const authorityEvent = 'cp6-workspace-authority-changed'
const verificationText = { UNKNOWN: '未知', PASS: '通过', FAIL: '未通过', INCONCLUSIVE: '结论待定', NOT_APPLICABLE: '有据不适用' }
function canReadSource(actions: string[] | undefined, root: string) {
  return can('query') && !!actions?.includes(root) && actions.every(key => permission.has(key))
}
const canReadSnapshot = (value: EngineeringIterationSnapshot) => canReadSource(value.requiredReadActions, 'plm-engineering-iteration:query')
const canReadSet = (value: RequirementSetSnapshot) => reads('sets') && canReadSource(value.requiredReadActions, 'plm-requirement-set:query')
function requireSnapshot(value: EngineeringIterationSnapshot) {
  if (!canReadSnapshot(value)) throw new Error('当前无权读取该对象或其准确来源。')
  return value
}
const legacyId = ref(''), legacy = ref<LegacyReference | null>(null)
const busy = ref(false), error = ref(''), notice = ref(''), scope = ref<EngineeringIterationScope | null>(null), pending = ref<PendingEngineeringIteration | null>(null)
const rows = ref<EngineeringIterationSnapshot[]>([]), page = ref(1), search = ref(''), project = ref<EngineeringIterationSnapshot | null>(null), iterations = ref<EngineeringIterationSnapshot[]>([]), childPage = ref(1), current = ref<EngineeringIterationSnapshot | null>(null)
function readOnlySnapshot(value: EngineeringIterationSnapshot) {
  return value.isCurrent === false || value.missing.includes('ENGINEERING_PRODUCT_REQUIRED') || !canReadSnapshot(value)
}
const rowReadOnly = computed(() => !!current.value && readOnlySnapshot(current.value))
const locked = computed(() => busy.value || !!pending.value || (!rowReadOnly.value && current.value?.body.iteration?.stage === 'IN_REVIEW'))
const editorLocked = computed(() => locked.value || rowReadOnly.value)
const creation = ref<EngineeringCreation | null>(null), department = ref(''), objectId = ref(''), reason = ref(''), projectDraft = ref<IterationProjectInput | null>(null), plan = ref<IterationPlan | null>(null), taskDraft = ref<IterationTaskPlan | null>(null)
const origin = ref<'NEW_PRODUCT' | 'CHANGE' | 'LEGACY_REVIEW'>('NEW_PRODUCT'), noParentReason = ref(''), work = computed(() => current.value?.body.iteration || null), projectMembers = computed(() => project.value?.body.project?.definition.members || [])
const members = ref<{ id: string; name: string }[]>([]), memberSearch = ref(''), memberChoice = ref(''), siteSearch = ref(''), siteOptions = ref<SourceChoice[]>([]), productSearch = ref(''), productOptions = ref<EngineeringVersion[]>([])
const setSearch = ref(''), setPage = ref(1), setChoices = ref<RequirementSetSnapshot[]>([]), setId = ref(''), setVersion = ref(''), selectedSet = ref<RequirementSetSnapshot | null>(null)
const submitTaskId = ref(''), deliverables = ref<EngineeringReference[]>([]), documentSearch = ref(''), documentChoices = ref<DocumentSnapshot[]>([]), documentId = ref(''), documentPage = ref(1), historyVersion = ref('1'), history = ref<EngineeringIterationSnapshot | null>(null)
const reviewDocuments = ref<DocumentSnapshot[]>([])
const copy = <T,>(v: T): T => JSON.parse(JSON.stringify(v)) as T, cryptoId = () => crypto.randomUUID()
let generation = 0, live = true
function memberName(id: string) { return members.value.find(m => m.id === id)?.name || (id === scope.value?.actorId ? '当前用户' : id) }
const originReady = computed(() => origin.value === 'NEW_PRODUCT' || origin.value === 'LEGACY_REVIEW' && reads('legacy') && !!legacy.value)
async function chooseLegacy() {
  await run(async check => {
    legacy.value = null
    const id = legacyId.value.trim()
    const value = response(await revisionApi.readLegacy(id))
    check()
    if (id !== legacyId.value.trim() || value.reference.id !== id || value.original.registration.product.id !== project.value?.body.project?.definition.product?.id)
      throw new Error('历史来源与当前项目产品不匹配。')
    legacy.value = value
  }, () => reads('legacy'))
}
const reviewOpen = ref(false)
async function refreshReviewIteration() { await run(async check => { const id = current.value?.reference.id; if (!id) return; const value = response(await api.read(id)); check(); current.value = requireSnapshot(value); plan.value = value.body.iteration ? copy(value.body.iteration.plan) : null }) }
function resetEditor() { legacyId.value = ''; legacy.value = null; impact.value = null; impactDifference.value = null; reviewOpen.value = false; current.value = null; creation.value = null; projectDraft.value = null; plan.value = null; taskDraft.value = null; objectId.value = ''; reason.value = department.value = ''; selectedSet.value = null; setChoices.value = []; setId.value = setVersion.value = ''; submitTaskId.value = ''; deliverables.value = []; documentChoices.value = []; reviewDocuments.value = []; documentId.value = ''; history.value = null; siteOptions.value = []; productOptions.value = [] }
function clearPrivate(keepListFilter = false) {
  resetEditor()
  project.value = null
  iterations.value = []; rows.value = []; members.value = []
  scope.value = null; pending.value = null; notice.value = ''
  memberSearch.value = memberChoice.value = siteSearch.value = productSearch.value = setSearch.value = documentSearch.value = noParentReason.value = ''
  historyVersion.value = '1'
  childPage.value = setPage.value = documentPage.value = 1
  if (!keepListFilter) { search.value = ''; page.value = 1 }
}
async function run(action: (check: () => void) => Promise<void>, allowed?: () => boolean) {
  if (busy.value) return
  const stamp = identityStamp(), epoch = generation
  const check = () => { requireIdentity(stamp); if (!live || epoch !== generation || !authenticationCanRead() || (allowed && !allowed())) throw new Error('身份已变化，请重新载入。') }
  busy.value = true; error.value = notice.value = ''
  try { check(); await action(check); check() }
  catch (e: any) { try { check(); if (e?.response?.status === 403) clearPrivate(); const message = e?.response?.data?.message || e?.message || ''; error.value = /^[A-Z][A-Z0-9_]+$/.test(message) ? '无法完成，请核对当前权限、准确来源、状态与版本。' : message || '暂时无法完成。' } catch { /* 已失效的响应不能恢复页面数据。 */ } }
  finally { try { check(); pending.value = scope.value ? pendingEngineeringIteration(scope.value) : null; busy.value = false } catch { if (live && epoch === generation) busy.value = false } }
}
async function reload() { await run(async check => { clearPrivate(true); if (!permission.loaded) await permission.loadMyActions(); check(); if (!can('query')) throw new Error('当前无权读取工程项目。'); const s = response(await api.scope()); check(); scope.value = s; const r = response(await api.list('PROJECT', undefined, search.value, page.value)); check(); rows.value = r.filter(canReadSnapshot) }) }
async function list(p: number) { await run(async check => { rows.value = []; const r = response(await api.list('PROJECT', undefined, search.value, p)); check(); rows.value = r.filter(canReadSnapshot); page.value = p }, () => can('query')) }
async function children(p: number) { await run(async check => { if (!project.value) return; iterations.value = []; const r = response(await api.list('ITERATION', project.value.reference.id, '', p)); check(); iterations.value = r.filter(canReadSnapshot); childPage.value = p }, () => can('query')) }
async function select(value: EngineeringIterationSnapshot, check: () => void) {
  requireSnapshot(value); resetEditor(); current.value = value; objectId.value = value.reference.id
  if (value.body.project) { project.value = value; projectDraft.value = copy(value.body.project.definition); const r = response(await api.list('ITERATION', value.reference.id)); check(); iterations.value = r.filter(canReadSnapshot); childPage.value = 1 }
  else if (value.body.iteration) { const p = response(await api.read(value.body.iteration.projectId)); check(); project.value = requireSnapshot(p); plan.value = copy(value.body.iteration.plan) }
  if (projectDraft.value?.site) siteOptions.value = [{ reference: projectDraft.value.site, code: '已采用场地' }]
  if (projectDraft.value?.product) productOptions.value = [{ reference: projectDraft.value.product, product: { name: '已采用工程产品' } } as EngineeringVersion]
}
async function open(id: string) { await run(async check => { resetEditor(); const value = response(await api.read(id)); check(); await select(value, check) }) }
async function newProject() { await run(async check => { resetEditor(); project.value = null; iterations.value = []; const context = response(await api.creationContext()); check(); if (context.tenantId !== scope.value?.tenantId || context.actorId !== scope.value?.actorId) throw new Error('当前身份已变化。'); creation.value = context; objectId.value = cryptoId(); projectDraft.value = { name: '', ownerId: context.actorId, members: [context.actorId], site: null, product: null, objective: '', startDate: null, endDate: null, milestones: [] } }) }
function newIteration() { if (!project.value || !scope.value || locked.value || readOnlySnapshot(project.value)) return; resetEditor(); objectId.value = cryptoId(); plan.value = { name: '', ownerId: scope.value.actorId, goal: '', startDate: '', endDate: '' }; origin.value = 'NEW_PRODUCT'; noParentReason.value = '' }
function definitiveRejection(error: unknown) {
  const reply = (error as { response?: { status: number; headers?: Record<string, unknown>; data?: { message?: string } } } | null)?.response
  if (!reply || !Number.isInteger(reply.status) || reply.status < 400 || reply.status >= 500) return false
  const retryAfter = reply.headers?.['retry-after'] ?? reply.headers?.['Retry-After']
  return retryAfter == null && ![408, 423, 425, 429].includes(reply.status)
    && !['TECHNICAL_RETRY', 'OPERATIONS_OUTCOME_UNKNOWN'].includes(reply.data?.message ?? '')
}
function saveCurrentRow(activeScope: EngineeringIterationScope, id: string, check: () => void,
  send: (operationId: string) => Promise<EngineeringEnvelope<EngineeringIterationResult>>) {
  function requireWritable() {
    check()
    if (objectId.value !== id || rowReadOnly.value || (!current.value && plan.value && (!project.value || readOnlySnapshot(project.value))))
      throw new Error('当前记录仅供核对，请重新选择可写记录。')
  }
  return saveEngineeringIteration(activeScope, id, requireWritable, async operationId => {
    try { return await send(operationId) }
    catch (error) {
      if (definitiveRejection(error)) {
        // 此处仍持有恢复模块的写锁，只处理刚发出的命令和它原来的存储范围。
        const original = pendingEngineeringIteration(activeScope)
        if (original?.operationId === operationId && original.objectId === id) {
          const { environmentId, evidenceMode, tenantId, actorId } = activeScope
          localStorage.removeItem(`cp6_engineeringIteration_operation_v1:${environmentId.toLowerCase()}:${evidenceMode}:${tenantId.toLowerCase()}:${actorId.toLowerCase()}`)
        }
      }
      throw error
    }
  })
}
async function write(action: string, fields: Partial<EngineeringIterationCommand> = {}) {
  await run(async check => {
    if (!scope.value || pending.value || rowReadOnly.value) return
    if (!reason.value.trim()) throw new Error('请填写本次操作原因。')
    const id = objectId.value
    const command: Omit<EngineeringIterationCommand, 'operationId'> = {
      objectId: id, action, expectedVersion: current.value?.reference.version ?? null,
      expectedEtag: current.value?.etag ?? null, reason: reason.value, ...copy(fields),
    }
    const saved = await saveCurrentRow(scope.value, id, check, operationId => api.save({ ...command, operationId }))
    check()
    if (saved.result) {
      const value = response(await api.read(saved.result.objectId))
      check()
      await select(value, check)
      notice.value = '已保存并核对原操作结果。'
    }
  })
}
const command = write
function saveProject() { if (!projectDraft.value) return; const p = copy(projectDraft.value); p.startDate ||= null; p.endDate ||= null; return write(current.value ? 'EDIT_PROJECT' : 'CREATE_PROJECT', { project: p, expectedAuthorityVersion: creation.value?.authorityVersion ?? null, departmentId: creation.value ? department.value || null : null }) }
function savePlan() { if (!plan.value || !project.value) return; if (current.value) return write('EDIT_PLAN', { plan: plan.value }); if (!selectedSet.value || !canReadSet(selectedSet.value) || !originReady.value) return
  const source = origin.value === 'LEGACY_REVIEW' && legacy.value ? { type: 'LEGACY_REVIEW' as const, legacyRef: legacy.value.reference } : { type: 'NEW_PRODUCT' as const, noParentReason: noParentReason.value }
  return write('CREATE_ITERATION', { projectId: project.value.reference.id, plan: plan.value, origin: source, requirementSet: selectedSet.value.reference }) }
function replaceInputs() { if (selectedSet.value && canReadSet(selectedSet.value)) return write('REPLACE_INPUTS', { requirementSet: selectedSet.value.reference }) }
function newTask() { if (!scope.value || editorLocked.value) return; taskDraft.value = { id: cryptoId(), title: '', ownerId: scope.value.actorId, confirmerId: '', weight: '', dueDate: '', acceptance: '' } }
function saveTask() { if (taskDraft.value) return write('SAVE_TASK', { task: taskDraft.value }) }
function submitTask() { return write('SUBMIT_TASK', { taskId: submitTaskId.value, deliverables: deliverables.value }) }
async function recover(close: boolean) { await run(async check => { if (!scope.value) return; const value = await resolveEngineeringIteration(scope.value, close, check); check(); if (value.result) { const v = response(await api.read(value.result.objectId)); check(); await select(v, check) } notice.value = value.state === 'UNKNOWN' ? '原结果仍未确认，请保留记录。' : '原操作已确认。' }) }
async function findMembers() { await run(async check => { const found = response(await api.members(memberSearch.value)); check(); members.value = [...members.value.filter(m => !found.some(x => x.id === m.id)), ...found] }, () => can('query')) }
function addMember() { if (projectDraft.value && members.value.some(m => m.id === memberChoice.value) && !projectDraft.value.members.includes(memberChoice.value)) projectDraft.value.members.push(memberChoice.value); memberChoice.value = '' }
async function findSites() { await run(async check => { const r = response(await api.sites(siteSearch.value)); check(); const saved = projectDraft.value?.site; siteOptions.value = saved && !r.some(x => x.reference.id === saved.id && x.reference.version === saved.version) ? [{ reference: saved, code: '已采用场地' }, ...r] : r }, () => reads('site')) }
async function findProducts() { await run(async check => { const r = response(await engineeringApi.list(productSearch.value)); check(); const saved = projectDraft.value?.product; productOptions.value = saved && !r.some(x => x.reference.id === saved.id && x.reference.version === saved.version) ? [{ reference: saved, product: { name: '已采用工程产品' } } as EngineeringVersion, ...r] : r }, () => reads('product')) }
async function findSets(p: number) { await run(async check => { setChoices.value = []; setId.value = ''; const r = response(await requirementSetApi.list(setSearch.value, p)); check(); setChoices.value = r.filter(canReadSet); setPage.value = p }, () => reads('sets')) }
async function chooseSet() { await run(async check => { selectedSet.value = null; if (!setChoices.value.some(s => s.reference.id === setId.value)) return; const value = response(await requirementSetApi.read(setId.value, setVersion.value || undefined)); check(); if (!canReadSet(value)) throw new Error('当前无权读取该需求集的准确来源。'); if (value.state !== 'APPROVED' || value.missing.length) throw new Error('此准确需求集尚未完成批准或其来源已不可用。'); selectedSet.value = value }, () => reads('sets')) }
async function findDocuments(p: number) { await run(async check => { documentChoices.value = []; documentId.value = ''; const r = response(await documentApi.list(undefined, documentSearch.value, p)); check(); documentChoices.value = r; documentPage.value = p }, () => reads('documents')) }
async function chooseDocument() { await run(async check => { const row = documentChoices.value.find(d => d.reference.id === documentId.value); if (!row) return; const value = response(await documentApi.read(row.reference.id, row.reference.version)); check(); if (!value.contentStatus.length || value.contentStatus.some(x => x.availability !== 'AVAILABLE')) throw new Error('该准确文档的文件当前不可用。'); deliverables.value = deliverables.value.filter(d => d.id !== value.reference.id).concat(value.reference); documentId.value = '' }, () => reads('documents')) }
async function inspectDeliverables(refs: EngineeringReference[]) { await run(async check => { reviewDocuments.value = []; const originals: DocumentSnapshot[] = []; for (const ref of refs) { const v = response(await documentApi.read(ref.id, ref.version)); check(); if (v.reference.owner !== ref.owner || v.reference.id !== ref.id || v.reference.version !== ref.version || v.reference.digest !== ref.digest) throw new Error('交付原件与准确引用不一致。'); originals.push(v) } reviewDocuments.value = originals }, () => reads('documents')) }
async function download(d: DocumentSnapshot, occurrence: string) { await run(async check => { const blob = await documentApi.download(d.reference.id, d.reference.version, occurrence); check(); const url = URL.createObjectURL(blob), link = document.createElement('a'); link.href = url; link.download = d.contentStatus.find(x => x.occurrenceId === occurrence)?.fileName || '交付原件'; link.click(); URL.revokeObjectURL(url) }, () => reads('documents')) }
async function readHistory() { await run(async check => { if (!current.value) return; history.value = null; const value = response(await api.read(current.value.reference.id, historyVersion.value)); check(); history.value = requireSnapshot(value) }, () => can('query')) }
function invalidate() { generation++; busy.value = false; error.value = ''; clearPrivate() }
watch(() => [permission.loaded, can('query')], () => { if (!can('query')) invalidate() }, { flush: 'sync' })
watch(() => permission.actionKeys, () => { if (scope.value) invalidate() }, { flush: 'sync', deep: true })
onMounted(() => { window.addEventListener(AUTH_EVENT, invalidate); window.addEventListener(authorityEvent, invalidate); void reload() })
onBeforeUnmount(() => { live = false; generation++; window.removeEventListener(AUTH_EVENT, invalidate); window.removeEventListener(authorityEvent, invalidate) })
</script>
<style scoped>
.iterations{max-width:1200px;margin:auto;padding:24px;color:var(--el-text-color-primary,#253047)}header{display:flex;justify-content:space-between;gap:12px;flex-wrap:wrap}section,article{border:1px solid var(--el-border-color,#d8dce3);border-radius:8px;padding:18px;margin:18px 0}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(240px,1fr));gap:14px}label{display:flex;flex-direction:column;gap:6px;margin:10px 0}input,textarea,select,button{font:inherit;padding:8px;border:1px solid var(--el-border-color,#c4cbd6);border-radius:5px}textarea{min-height:70px}button{cursor:pointer;margin:5px}button:disabled{cursor:default;opacity:.55}fieldset{border:0;padding:0;min-width:0}table{width:100%;text-align:left;border-collapse:collapse}th,td{border-bottom:1px solid #d8dce3;padding:10px}pre{white-space:pre-wrap;overflow-wrap:anywhere}p,li{overflow-wrap:anywhere}[role=alert]{color:#b42318}[role=status]{color:#167044}@media(max-width:640px){.iterations{padding:12px}section,article{padding:12px}.grid{grid-template-columns:1fr}}
</style>
