// ينسخ ملفات pdf.js المساندة (الخطوط وفك ضغط الصور الممسوحة) لتعمل المعاينة دون إنترنت
import { cpSync, mkdirSync, rmSync } from 'node:fs'
rmSync('public/pdfjs', { recursive: true, force: true })
mkdirSync('public/pdfjs', { recursive: true })
for (const d of ['cmaps', 'standard_fonts', 'wasm', 'iccs']) cpSync(`node_modules/pdfjs-dist/${d}`, `public/pdfjs/${d}`, { recursive: true })
