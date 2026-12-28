// 从标准输入解析隔离测试生成的原始 PDF。禁止系统字体后备。
import { readFileSync } from 'node:fs'
import { getDocument } from 'pdfjs-dist/legacy/build/pdf.mjs'

const raw = readFileSync(0)
if (!raw.includes('/FontFile2')) throw Error('未嵌入 TrueType 字体')
const doc = await getDocument({ data: new Uint8Array(raw), useSystemFonts: false }).promise
const pages = []
for (let i = 1; i <= doc.numPages; i++) {
  const page = await doc.getPage(i)
  const { items } = await page.getTextContent()
  let last = Infinity
  let text = ''
  for (const item of items) {
    if (!item.str?.trim()) continue
    const [, , , , x, y] = item.transform
    if (x < 40 || x + item.width > page.view[2] - 40 || y < 40 || y > page.view[3] - 40 ||
        (last !== y && last - y < item.height)) throw Error('文字越界或重叠')
    last = y
    text += item.str
  }
  pages.push(text)
}
// 测试宿主的重定向管道可能采用本机代码页。仅传输 ASCII，JSON 反序列化后逐字核对。
console.log(JSON.stringify(pages).replace(/[^\x00-\x7f]/g, c =>
  '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0')))
