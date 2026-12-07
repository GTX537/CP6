export const creditExposureMessages = {
  'zh-CN': {
    unknown: '信用敞口待确认，当前来源证据不完整。',
    redacted: '当前权限无法查看信用敞口金额。',
    amounts: '信用敞口 {total} {currency}（应收 {arBooked}，订单未开票 {unbilled}，有效预留 {reserved}）。来源截至 {sourceAsOf}。',
  },
  'zh-TW': {
    unknown: '信用曝險待確認，目前的來源證據不完整。',
    redacted: '目前的權限無法查看信用曝險金額。',
    amounts: '信用曝險 {total} {currency}（應收 {arBooked}，訂單未開票 {unbilled}，有效預留 {reserved}）。來源截至 {sourceAsOf}。',
  },
  en: {
    unknown: 'Credit exposure is unknown because source evidence is incomplete.',
    redacted: 'Your current access does not include credit exposure amounts.',
    amounts: 'Credit exposure {total} {currency} (receivables {arBooked}, unbilled orders {unbilled}, active reservations {reserved}). Sources as of {sourceAsOf}.',
  },
  ja: {
    unknown: '与信エクスポージャーを確認できません。根拠資料が不足しています。',
    redacted: '現在の権限では与信エクスポージャーの金額を表示できません。',
    amounts: '与信エクスポージャー {total} {currency}（売掛残高 {arBooked}、未請求受注 {unbilled}、有効な予約 {reserved}）。情報時点 {sourceAsOf}。',
  },
  ko: {
    unknown: '출처 증빙이 충분하지 않아 신용 익스포저를 확인할 수 없습니다.',
    redacted: '현재 권한으로는 신용 익스포저 금액을 볼 수 없습니다.',
    amounts: '신용 익스포저 {total} {currency} (매출채권 {arBooked}, 미청구 주문 {unbilled}, 유효 예약 {reserved}). 출처 기준 시각 {sourceAsOf}.',
  },
}
