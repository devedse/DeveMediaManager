import '@fontsource-variable/inter/index.css'
import './styles.css'
import 'vuetify/styles'
import { createApp, watchEffect } from 'vue'
import { createVuetify } from 'vuetify'
import { aliases, mdi } from 'vuetify/iconsets/mdi-svg'
import App from './App.vue'
import { router } from './router'
import { themeName, themes } from './theme'

const vuetify = createVuetify({
  icons: { defaultSet: 'mdi', aliases, sets: { mdi } },
  theme: { defaultTheme: themeName.value, themes },
  defaults: {
    VBtn: { rounded: 'lg', variant: 'flat' },
    VTextField: { variant: 'outlined', density: 'compact', color: 'accent', bgColor: 'field', hideDetails: true },
    VSelect: { variant: 'outlined', density: 'compact', color: 'accent', bgColor: 'field', hideDetails: true },
    VAutocomplete: { variant: 'outlined', density: 'compact', color: 'accent', bgColor: 'field', hideDetails: true },
    VSwitch: { color: 'primary', density: 'compact', inset: true, hideDetails: true },
    VCheckbox: { color: 'accent', density: 'compact', hideDetails: true },
    VCard: { rounded: 'xl', elevation: 0 },
    VTooltip: { location: 'top' },
  },
})

watchEffect(() => {
  vuetify.theme.change(themeName.value)
  document.documentElement.dataset.theme = themeName.value
  document.querySelector('meta[name="theme-color"]')?.setAttribute('content', themes[themeName.value].colors.background)
})

// Text that changes from one font to another moves everything around it. So wait for the font, but not too long.
const font = document.fonts.load('16px "Inter Variable"')
await Promise.race([font, new Promise((resolve) => setTimeout(resolve, 1500))]).catch(() => {})

createApp(App).use(router).use(vuetify).mount('#app')
