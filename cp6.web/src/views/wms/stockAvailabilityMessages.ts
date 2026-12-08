export const stockAvailabilityMessages: Record<string, {
  title: string
  loading: string
  unknown: string
  failed: string
  reserved: string
  blocked: string
  overlap: string
}> = {
  'zh-CN': {
    title: '生产可用量', loading: '正在读取可用量…', unknown: '限制范围证据不完整，可用量未知。',
    failed: '无法读取生产可用量。', reserved: '实存占用量', blocked: '受限并集量', overlap: '重叠量',
  },
  'zh-TW': {
    title: '生產可用量', loading: '正在讀取可用量…', unknown: '限制範圍證據不完整，可用量未知。',
    failed: '無法讀取生產可用量。', reserved: '實存占用量', blocked: '受限聯集量', overlap: '重疊量',
  },
  en: {
    title: 'Available for production', loading: 'Reading availability…', unknown: 'Availability is unknown because restriction coverage is incomplete.',
    failed: 'Could not read production availability.', reserved: 'Backed reservations', blocked: 'Restricted or reserved', overlap: 'Overlapping quantity',
  },
  ja: {
    title: '生産利用可能数量', loading: '利用可能数量を取得中…', unknown: '制約範囲の証跡が不足しているため、利用可能数量は不明です。',
    failed: '生産利用可能数量を取得できませんでした。', reserved: '現物引当数量', blocked: '制約・引当対象数量', overlap: '重複数量',
  },
  ko: {
    title: '생산 가용 수량', loading: '가용 수량을 조회하는 중…', unknown: '제한 범위 증빙이 불완전하여 가용 수량을 알 수 없습니다.',
    failed: '생산 가용 수량을 조회할 수 없습니다.', reserved: '실재고 예약 수량', blocked: '제한 또는 예약 수량', overlap: '중복 수량',
  },
}
