import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr'
import { useQueryClient } from '@tanstack/react-query'
import { createContext, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { get, post } from './api'
import { signOut } from './session'
import type { Notice } from './types'
import { useToast } from './ui'

interface Rt { hub: HubConnection; state: 'connecting' | 'online' | 'offline'; online: number[]; busy: number[]; live: Notice[]; dismiss: (id: number) => void; sound: boolean; setSound: (v: boolean) => void }
const Ctx = createContext<Rt>(null!)
export const useRt = () => useContext(Ctx)

let audio: AudioContext | undefined
/** تنبيه صوتي مولَّد محلياً، بلا ملفات خارجية. */
export function beep(urgent = false) {
  try {
    audio ??= new AudioContext()
    const t = audio.currentTime
    ;(urgent ? [880, 660, 880] : [660, 880]).forEach((f, i) => {
      const o = audio!.createOscillator(), g = audio!.createGain()
      o.frequency.value = f
      g.gain.setValueAtTime(0.0001, t + i * 0.16)
      g.gain.exponentialRampToValueAtTime(0.18, t + i * 0.16 + 0.02)
      g.gain.exponentialRampToValueAtTime(0.0001, t + i * 0.16 + 0.15)
      o.connect(g).connect(audio!.destination)
      o.start(t + i * 0.16)
      o.stop(t + i * 0.16 + 0.16)
    })
  } catch { /* المتصفح يمنع الصوت قبل أول تفاعل */ }
}

export function RealtimeProvider({ children }: { children: ReactNode }) {
  const qc = useQueryClient()
  const toast = useToast()
  const [state, setState] = useState<Rt['state']>('connecting')
  const [presence, setPresence] = useState<{ online: number[]; busy: number[] }>({ online: [], busy: [] })
  const [live, setLive] = useState<Notice[]>([])
  const [sound, setSoundState] = useState(() => localStorage.getItem('dms.sound') !== 'off')
  const soundRef = useRef(sound)
  soundRef.current = sound
  const hub = useMemo(() => new HubConnectionBuilder().withUrl('/hub').withAutomaticReconnect({ nextRetryDelayInMilliseconds: c => Math.min(1000 * 1.6 ** c.previousRetryCount, 8000) }).configureLogging(LogLevel.None).build(), [])

  useEffect(() => {
    let stopped = false
    /** بعد كل اتصال: تأكيد وصول ما فات أثناء الانقطاع، ثم تحديث كل البيانات المعروضة. */
    const sync = async () => {
      setState('online')
      const n = await get<{ items: Notice[] }>('/notifications?size=1').catch(() => null)
      if (n?.items[0]) post('/notifications/delivered', { id: n.items[0].id }).catch(() => {})
      post('/conversations/delivered').catch(() => {})
      get('/presence').then(setPresence).catch(() => {})
      qc.invalidateQueries()
    }
    hub.on('presence', setPresence)
    hub.on('notification', (n: Notice) => {
      post('/notifications/delivered', { id: n.id }).catch(() => {})
      setLive(l => [n, ...l].slice(0, 4))
      if (soundRef.current) beep(n.priority === 'Urgent')
      qc.invalidateQueries({ queryKey: ['notifications'] })
      qc.invalidateQueries({ queryKey: ['dashboard'] })
    })
    hub.on('notificationsRead', () => qc.invalidateQueries({ queryKey: ['notifications'] }))
    hub.on('tx', ({ id }: { id: number }) => { for (const k of [['tx', id], ['books'], ['referrals'], ['dashboard']]) qc.invalidateQueries({ queryKey: k }) })
    hub.on('message', (m: { conversationId: number; id: number }) => {
      post(`/conversations/${m.conversationId}/delivered`, { id: m.id }).catch(() => {})
      qc.invalidateQueries({ queryKey: ['conversations'] })
      qc.invalidateQueries({ queryKey: ['messages', m.conversationId] })
    })
    hub.on('messageStatus', () => qc.invalidateQueries({ queryKey: ['conversations'] }))
    hub.on('conversation', ({ id }: { id: number }) => { qc.invalidateQueries({ queryKey: ['conversations'] }); qc.invalidateQueries({ queryKey: ['messages', id] }) })
    hub.on('devices', () => qc.invalidateQueries({ queryKey: ['devices'] }))
    hub.on('directory', () => qc.invalidateQueries({ queryKey: ['directory'] }))
    hub.on('settings', () => qc.invalidateQueries({ queryKey: ['me'] }))
    hub.on('sessionEnded', ({ reason }: { reason: string }) => { toast('انتهت الجلسة: ' + reason, 'error'); stopped = true; hub.stop(); signOut(qc) })
    hub.on('restored', () => location.reload())
    hub.onreconnecting(() => setState('offline'))
    hub.onreconnected(sync)
    const start = async () => {
      while (!stopped && hub.state === HubConnectionState.Disconnected) {
        try { await hub.start(); if (stopped) hub.stop(); else await sync(); return } catch { setState('offline'); await new Promise(r => setTimeout(r, 3000)) }
      }
    }
    hub.onclose(() => { if (!stopped) { setState('offline'); start() } })
    start()
    return () => { stopped = true; hub.stop() }
  }, [hub, qc, toast])

  const setSound = (v: boolean) => { localStorage.setItem('dms.sound', v ? 'on' : 'off'); setSoundState(v); if (v) beep() }
  return <Ctx.Provider value={{ hub, state, ...presence, live, dismiss: id => setLive(l => l.filter(n => n.id !== id)), sound, setSound }}>{children}</Ctx.Provider>
}

export function PresenceDot({ unitId }: { unitId: number }) {
  const { online, busy } = useRt()
  const s = busy.includes(unitId) ? 'busy' : online.includes(unitId) ? 'online' : 'offline'
  return <span className={`presence ${s}`} title={{ busy: 'مشغول بمكالمة', online: 'متاح', offline: 'غير متصل' }[s]} aria-label={{ busy: 'مشغول', online: 'متاح', offline: 'غير متصل' }[s]} />
}
