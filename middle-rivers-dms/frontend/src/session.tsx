import { useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query'
import { createContext, useContext, useEffect, type ReactNode } from 'react'
import { ApiError, get, onUnauthenticated, setCsrf } from './api'
import type { Me, Unit } from './types'

const Ctx = createContext<Me | null>(null)
export const useMe = () => useContext(Ctx)!
export const useCan = () => { const me = useMe(); return (p: string) => me.permissions.includes(p) }
export const useUnits = () => useQuery({ queryKey: ['directory'], queryFn: () => get<Unit[]>('/directory'), staleTime: 300_000 }).data ?? []

/** إنهاء الجلسة محلياً: تُمحى كل البيانات المعروضة وتظهر شاشة الدخول.
 *  يبقى استعلام «me» نفسه لأن الواجهة تراقبه؛ حذفه يترك الشاشة السابقة ظاهرة. */
export function signOut(qc: QueryClient) {
  qc.cancelQueries()
  qc.removeQueries({ predicate: q => q.queryKey[0] !== 'me' })
  qc.setQueryData(['me'], null)
}

export function useMeQuery() {
  const qc = useQueryClient()
  useEffect(() => { onUnauthenticated.handler = () => { if (qc.getQueryData(['me'])) signOut(qc) } }, [qc])
  return useQuery({
    queryKey: ['me'], staleTime: Infinity, retry: (n, e) => (e as ApiError).status === 0 && n < 100, retryDelay: 2000,
    queryFn: async () => {
      try { const me = await get<Me>('/auth/me'); setCsrf(me.csrf); return me } catch (e) { if ((e as ApiError).status === 401) return null; throw e }
    },
  })
}
export const SessionProvider = ({ me, children }: { me: Me; children: ReactNode }) => <Ctx.Provider value={me}>{children}</Ctx.Provider>
