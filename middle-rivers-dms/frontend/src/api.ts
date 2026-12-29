export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string) { super(message) }
}

let csrf = ''
export const setCsrf = (t: string) => { csrf = t }

/** يُستدعى عند انتهاء الجلسة من أي طلب. */
export const onUnauthenticated = { handler: () => {} }

async function parse(r: Response) {
  if (r.status === 204) return undefined
  const text = await r.text()
  let body: any
  try { body = text ? JSON.parse(text) : undefined } catch { /* استجابة غير متوقعة من وسيط */ }
  if (r.ok) return body
  if (r.status === 401 && body?.code === 'unauthenticated') onUnauthenticated.handler()
  throw new ApiError(r.status, body?.code ?? '', body?.message ?? 'تعذر إكمال الطلب')
}

export async function request<T = any>(method: string, url: string, body?: unknown): Promise<T> {
  let r: Response
  try {
    r = await fetch('/api' + url, { method, credentials: 'same-origin', headers: { ...(body !== undefined && { 'Content-Type': 'application/json' }), ...(method !== 'GET' && { 'X-CSRF': csrf }) }, body: body === undefined ? undefined : JSON.stringify(body) })
  } catch { throw new ApiError(0, 'offline', 'لا يوجد اتصال بالخادم') }
  return parse(r) as Promise<T>
}

export const get = <T = any>(url: string) => request<T>('GET', url)
export const post = <T = any>(url: string, body: unknown = {}) => request<T>('POST', url, body)
export const put = <T = any>(url: string, body: unknown) => request<T>('PUT', url, body)
export const del = <T = any>(url: string) => request<T>('DELETE', url)

const wait = (ms: number) => new Promise(r => setTimeout(r, ms))

/**
 * إرسال لا يضيع بانقطاع الشبكة: يعيد المحاولة حتى يصل الطلب.
 * آمن لأن كل طلب يحمل clientKey فريداً يمنع الخادم من تكرار السجل.
 */
export async function postReliable<T = any>(url: string, body: { clientKey: string }, onWaiting?: (waiting: boolean) => void): Promise<T> {
  for (let delay = 1000; ; delay = Math.min(delay * 1.6, 8000)) {
    try {
      const r = await post<T>(url, body)
      onWaiting?.(false)
      return r
    } catch (e) {
      if (!(e instanceof ApiError) || (e.status !== 0 && e.status !== 503)) throw e
      onWaiting?.(true)
      await wait(delay)
    }
  }
}

export interface UploadedFile { id: string; fileName: string; extension: string; contentType: string; size: number }

export function upload(file: File, onProgress: (ratio: number) => void, signal?: AbortSignal): Promise<UploadedFile> {
  return new Promise((resolve, reject) => {
    const x = new XMLHttpRequest()
    x.open('PUT', '/api/files?name=' + encodeURIComponent(file.name))
    x.setRequestHeader('X-CSRF', csrf)
    x.setRequestHeader('Content-Type', 'application/octet-stream')
    x.upload.onprogress = e => e.lengthComputable && onProgress(e.loaded / e.total)
    x.onload = () => {
      let b: any
      try { b = JSON.parse(x.responseText) } catch { /* تجاهل */ }
      if (x.status === 200) resolve(b)
      else reject(new ApiError(x.status, b?.code ?? '', b?.message ?? 'تعذر رفع الملف'))
    }
    x.onerror = () => reject(new ApiError(0, 'offline', 'انقطع الاتصال أثناء رفع الملف'))
    x.onabort = () => reject(new ApiError(0, 'aborted', 'أُلغي الرفع'))
    signal?.addEventListener('abort', () => x.abort())
    x.send(file)
  })
}

export const fileUrl = (id: string, inline = false) => `/api/files/${id}${inline ? '?inline=true' : ''}`

export function qs(o: Record<string, unknown>) {
  const p = new URLSearchParams()
  for (const [k, v] of Object.entries(o)) if (v !== undefined && v !== null && v !== '' && v !== false) p.set(k, String(v))
  const s = p.toString()
  return s ? '?' + s : ''
}
