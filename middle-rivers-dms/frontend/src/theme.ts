export type Theme = 'light' | 'dark'
export const currentTheme = (): Theme => (localStorage.getItem('dms.theme') as Theme) ?? (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light')
export function applyTheme(t: Theme = currentTheme(), save = false) {
  document.documentElement.dataset.theme = t
  if (save) localStorage.setItem('dms.theme', t)
}
