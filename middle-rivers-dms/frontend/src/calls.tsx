import { Mic, MicOff, Phone, PhoneOff } from 'lucide-react'
import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { clock } from './labels'
import { beep, useRt } from './realtime'
import { Button, useToast } from './ui'

type Phase = 'outgoing' | 'incoming' | 'connecting' | 'active' | 'reconnecting'
interface CallState { id: string; unit: string; phase: Phase; since?: number }
const Ctx = createContext<{ call: CallState | null; start: (unitId: number, unit: string) => void }>(null!)
export const useCalls = () => useContext(Ctx)

const endText: Record<string, string> = {
  ended: 'انتهت المكالمة', rejected: 'رُفضت المكالمة', noAnswer: 'لا يوجد رد', missed: 'فاتتكم مكالمة', cancelled: 'أُلغيت المكالمة', answeredElsewhere: 'رُدّ على المكالمة من جهاز آخر في القسم', disconnected: 'انقطع اتصال الطرف الآخر',
}

async function microphone() {
  if (!navigator.mediaDevices) throw new Error('المكالمات تتطلب فتح النظام عبر HTTPS بشهادة موثوقة على هذا الجهاز')
  try { return await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true } }) }
  catch (e) { throw new Error((e as DOMException).name === 'NotFoundError' ? 'لا يوجد ميكروفون موصول بهذا الجهاز' : 'لم يُسمح باستخدام الميكروفون. اسمحوا به من إعدادات المتصفح.') }
}

export function CallProvider({ children }: { children: ReactNode }) {
  const { hub } = useRt()
  const toast = useToast()
  const qc = useQueryClient()
  const [call, setCallState] = useState<CallState | null>(null)
  const [muted, setMuted] = useState(false)
  const [now, setNow] = useState(Date.now())
  const current = useRef<CallState | null>(null)
  const pc = useRef<RTCPeerConnection | null>(null)
  const mic = useRef<MediaStream | null>(null)
  const queue = useRef<RTCIceCandidateInit[]>([])
  const audio = useRef<HTMLAudioElement>(null)
  const setCall = (c: CallState | null) => { current.current = c; setCallState(c) }

  const cleanup = () => {
    pc.current?.close(); pc.current = null
    mic.current?.getTracks().forEach(t => t.stop()); mic.current = null
    queue.current = []
    setMuted(false); setCall(null)
    qc.invalidateQueries({ queryKey: ['calls'] })
  }
  const hangup = async () => { const c = current.current; cleanup(); if (c) { await hub.invoke('EndCall', c.id).catch(() => {}); qc.invalidateQueries({ queryKey: ['calls'] }) } }

  /** اتصال مباشر داخل الشبكة: لا خوادم STUN/TURN خارجية، ومرشحات المضيف المحلية تكفي. */
  const connect = (id: string) => {
    const p = new RTCPeerConnection({ iceServers: [] })
    pc.current = p
    mic.current!.getTracks().forEach(t => p.addTrack(t, mic.current!))
    const send = (o: unknown) => hub.invoke('Signal', id, JSON.stringify(o)).catch(() => {})
    p.onicecandidate = e => { if (e.candidate) send({ candidate: e.candidate }) }
    p.ontrack = e => { if (audio.current) { audio.current.srcObject = e.streams[0]; audio.current.play().catch(() => {}) } }
    p.onconnectionstatechange = () => {
      const c = current.current
      if (!c) return
      if (p.connectionState === 'connected') setCall({ ...c, phase: 'active', since: c.since ?? Date.now() })
      if (p.connectionState === 'disconnected') setCall({ ...c, phase: 'reconnecting' })
      if (p.connectionState === 'failed') { toast('تعذر نقل الصوت بين الجهازين. تحققوا من جدار الحماية على الجهازين.', 'error'); hangup() }
    }
    return { p, send }
  }

  useEffect(() => {
    const ring = setInterval(() => { const ph = current.current?.phase; if (ph === 'incoming') beep(true); else if (ph === 'outgoing') beep() }, 2200)
    const tick = setInterval(() => setNow(Date.now()), 1000)
    hub.on('callIncoming', (c: { id: string; unit: string }) => { if (!current.current) { setCall({ id: c.id, unit: c.unit, phase: 'incoming' }); beep(true) } })
    hub.on('callAnswered', async ({ id }: { id: string }) => {
      if (current.current?.id !== id || !mic.current) return
      setCall({ ...current.current, phase: 'connecting' })
      const { p, send } = connect(id)
      await p.setLocalDescription(await p.createOffer())
      send({ sdp: p.localDescription })
    })
    hub.on('callSignal', async ({ id, payload }: { id: string; payload: string }) => {
      if (current.current?.id !== id || !pc.current) return
      const p = pc.current, m = JSON.parse(payload)
      if (m.sdp) {
        await p.setRemoteDescription(m.sdp)
        for (const c of queue.current.splice(0)) await p.addIceCandidate(c).catch(() => {})
        if (m.sdp.type === 'offer') { await p.setLocalDescription(await p.createAnswer()); hub.invoke('Signal', id, JSON.stringify({ sdp: p.localDescription })).catch(() => {}) }
      } else if (m.candidate) { if (p.remoteDescription) await p.addIceCandidate(m.candidate).catch(() => {}); else queue.current.push(m.candidate) }
    })
    hub.on('callEnded', ({ id, reason }: { id: string; reason: string }) => {
      const c = current.current
      if (c?.id !== id) return
      // الجهاز الذي ردّ فعلاً يتجاهل إشعار «رُدّ من جهاز آخر»
      if (reason === 'answeredElsewhere' && c.phase !== 'incoming') return
      cleanup(); toast(endText[reason] ?? 'انتهت المكالمة')
    })
    const drop = () => { if (current.current) { cleanup(); toast('انقطع الاتصال بالخادم فانتهت المكالمة', 'error') } }
    hub.onreconnecting(drop)
    return () => { clearInterval(ring); clearInterval(tick); for (const e of ['callIncoming', 'callAnswered', 'callSignal', 'callEnded']) hub.off(e) }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [hub])

  const start = async (unitId: number, unit: string) => {
    if (current.current) { toast('لديكم مكالمة جارية', 'error'); return }
    try {
      mic.current = await microphone()
      const r = await hub.invoke<{ ok: boolean; id?: string; message?: string }>('StartCall', unitId)
      if (!r.ok) throw new Error(r.message)
      setCall({ id: r.id!, unit, phase: 'outgoing' })
    } catch (e) { cleanup(); toast((e as Error).message, 'error') }
  }

  const answer = async () => {
    const c = current.current!
    try {
      mic.current = await microphone()
      connect(c.id)
      if (!(await hub.invoke<boolean>('AnswerCall', c.id))) throw new Error('انتهت المكالمة قبل الرد')
      if (current.current) setCall({ ...current.current, phase: current.current.phase === 'incoming' ? 'connecting' : current.current.phase })
    } catch (e) { toast((e as Error).message, 'error'); hangup() }
  }
  const mute = () => { const on = !muted; mic.current?.getAudioTracks().forEach(t => { t.enabled = !on }); setMuted(on) }

  return (
    <Ctx.Provider value={{ call, start }}>
      {children}
      <audio ref={audio} autoPlay />
      {call && (
        <section className={`call call-${call.phase}`} role="dialog" aria-label="مكالمة صوتية">
          <div className="call-info">
            <strong>{call.unit}</strong>
            <span data-testid="call-phase">{call.phase === 'active' && call.since ? clock((now - call.since) / 1000) : { outgoing: 'جارٍ الاتصال…', incoming: 'مكالمة واردة', connecting: 'جارٍ وصل الصوت…', reconnecting: 'الصوت متقطع، تجري إعادة الوصل…', active: '' }[call.phase]}</span>
          </div>
          {call.phase === 'incoming' && <Button kind="primary" icon={<Phone size={16} />} onClick={answer}>رد</Button>}
          {(call.phase === 'active' || call.phase === 'reconnecting') && <Button icon={muted ? <MicOff size={16} /> : <Mic size={16} />} aria-pressed={muted} onClick={mute}>{muted ? 'إلغاء الكتم' : 'كتم'}</Button>}
          <Button kind="danger" icon={<PhoneOff size={16} />} onClick={hangup}>{call.phase === 'incoming' ? 'رفض' : 'إنهاء'}</Button>
        </section>
      )}
    </Ctx.Provider>
  )
}
