import { createHash } from 'node:crypto'
import { readFile, writeFile } from 'node:fs/promises'

const html = await readFile(new URL('../dist/index.html', import.meta.url))
const file = new URL('../dist/sw.js', import.meta.url)
const worker = await readFile(file, 'utf8')
if (!worker.includes('__CACHE_VERSION__')) throw new Error('Service Worker cache version placeholder missing')
const hash = createHash('sha256').update(html).update(worker).digest('hex').slice(0, 16)
await writeFile(file, worker.replaceAll('__CACHE_VERSION__', hash))
