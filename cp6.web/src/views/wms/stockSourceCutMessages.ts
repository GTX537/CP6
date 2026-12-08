export const stockSourceCutMessages = {
  'zh-CN': {
    title: '库存切点', capture: '捕获当前账本', recover: '查询原切点', next: '下一页', download: '下载库存 CSV',
    unknown: '部分事实未证实。未知数量以空值保留。', pending: '捕获结果未明。请查询原切点。',
    failed: '无法读取库存切点。', kind: '事实类型', detail: '原件明细', previous: '历史切点编号',
    retry: '按原键重试', rolledBack: '捕获已回滚，可以按原键重试。',
  },
  'zh-TW': {
    title: '庫存截點', capture: '擷取目前帳本', recover: '查詢原截點', next: '下一頁', download: '下載庫存 CSV',
    unknown: '部分事實尚未證實。未知數量保留為空值。', pending: '擷取結果未明。請查詢原截點。',
    failed: '無法讀取庫存截點。', kind: '事實類型', detail: '原件明細', previous: '歷史截點編號',
    retry: '以原鍵重試', rolledBack: '擷取已回滾，可以原鍵重試。',
  },
  en: {
    title: 'Inventory snapshot', capture: 'Capture current ledger', recover: 'Look up snapshot', next: 'Next page', download: 'Download inventory CSV',
    unknown: 'Some facts are unverified. Unknown quantities are blank.', pending: 'Capture outcome is unknown. Look up the original snapshot.',
    failed: 'Could not read the inventory snapshot.', kind: 'Fact type', detail: 'Original details', previous: 'Historical snapshot ID',
    retry: 'Retry with original key', rolledBack: 'The capture rolled back. You can retry with the original key.',
  },
  ja: {
    title: '在庫スナップショット', capture: '現在の台帳を保存', recover: '保存済みの結果を照会', next: '次のページ', download: '在庫 CSV をダウンロード',
    unknown: '未確認の事実があります。不明な数量は空欄です。', pending: '保存結果が不明です。元の結果を照会してください。',
    failed: '在庫スナップショットを取得できませんでした。', kind: '事実の種類', detail: '原本の詳細', previous: '履歴スナップショット ID',
    retry: '元のキーで再実行', rolledBack: '保存はロールバックされました。元のキーで再実行できます。',
  },
  ko: {
    title: '재고 스냅샷', capture: '현재 장부 저장', recover: '원본 결과 조회', next: '다음 페이지', download: '재고 CSV 다운로드',
    unknown: '확인되지 않은 사실이 있습니다. 알 수 없는 수량은 비어 있습니다.', pending: '저장 결과를 확인할 수 없습니다. 원본 결과를 조회하세요.',
    failed: '재고 스냅샷을 읽을 수 없습니다.', kind: '사실 유형', detail: '원본 상세', previous: '과거 스냅샷 ID',
    retry: '원래 키로 재시도', rolledBack: '저장이 롤백되었습니다. 원래 키로 다시 시도할 수 있습니다.',
  },
}
