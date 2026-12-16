import {button, icon} from './common.js'

export const isLight = () => document.documentElement.dataset.theme === 'light'

export function themeButton(){
 const toggle=button('',null,change,'theme-toggle')
 // Keep the editor selection and keyboard focus when switching with the mouse.
 toggle.onmousedown=e=>{if(e.button===0)e.preventDefault()}
 function label(){
  const light=isLight()
  toggle.title=light?'Skift til mørkt tema':'Skift til lyst tema'
  toggle.setAttribute('aria-label',toggle.title)
  toggle.replaceChildren(icon(light?'Moon':'Sun',18))
 }
 function change(){
  const theme=isLight()?'dark':'light'
  document.documentElement.dataset.theme=theme
  document.querySelector('meta[name="color-scheme"]').content=theme
  label()
  document.dispatchEvent(new Event('studio-theme'))
  // This preference is independent of the authenticated session.
  try {document.cookie='__Host-ml-theme='+theme+'; Path=/; Max-Age=31536000; SameSite=Lax; Secure'} catch {}
 }
 label()
 return toggle
}
