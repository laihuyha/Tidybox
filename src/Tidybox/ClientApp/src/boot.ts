import { openWith, wantsNext } from './next/choice'

if (wantsNext()) import('./next/main').catch(err => {
  console.error('The new look failed to load, going back to the old one', err)
  openWith(false)
})
else void import('./main')
