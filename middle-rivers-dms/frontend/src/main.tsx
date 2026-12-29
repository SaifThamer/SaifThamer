import '@fontsource/ibm-plex-sans-arabic/arabic-400.css'
import '@fontsource/ibm-plex-sans-arabic/arabic-500.css'
import '@fontsource/ibm-plex-sans-arabic/arabic-600.css'
import '@fontsource/ibm-plex-sans-arabic/arabic-700.css'
import '@fontsource/ibm-plex-sans-arabic/latin-400.css'
import '@fontsource/ibm-plex-sans-arabic/latin-500.css'
import '@fontsource/ibm-plex-sans-arabic/latin-600.css'
import '@fontsource/ibm-plex-sans-arabic/latin-700.css'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router-dom'
import { ApiError } from './api'
import { App } from './App'
import './styles.css'
import { applyTheme } from './theme'
import { ToastProvider } from './ui'

applyTheme()
const qc = new QueryClient({
  defaultOptions: {
    // networkMode: «always» لأن الشبكة المحلية بلا إنترنت قد تجعل المتصفح يظن نفسه غير متصل
    queries: { networkMode: 'always', staleTime: 5_000, refetchOnWindowFocus: true, retry: (n, e) => { const s = (e as ApiError).status; return (s === 0 || s >= 500) && n < 3 } },
    mutations: { networkMode: 'always' },
  },
})
// دون انتقالات مؤجلة: وإلا يتغير الفلتر في العنوان ويبقى الجدول القديم قابلاً للضغط لحظة على الأجهزة البطيئة
createRoot(document.getElementById('root')!).render(<QueryClientProvider client={qc}><BrowserRouter useTransitions={false}><ToastProvider><App /></ToastProvider></BrowserRouter></QueryClientProvider>)
