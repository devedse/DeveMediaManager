import '@fontsource-variable/inter/index.css'
import './styles.css'
import 'vuetify/styles'
import { createApp } from 'vue'
import { createVuetify } from 'vuetify'
import { aliases, mdi } from 'vuetify/iconsets/mdi-svg'
import App from './App.vue'
import { router } from './router'

const vuetify = createVuetify({
  icons: { defaultSet: 'mdi', aliases, sets: { mdi } },
  theme: {
    defaultTheme: 'dark',
    themes: {
      dark: {
        dark: true,
        colors: {
          background: '#0e1116',
          surface: '#171b22',
          'surface-light': '#1e242e',
          'surface-bright': '#262d39',
          'surface-variant': '#2a313d',
          'on-surface-variant': '#e4e9f0',
          primary: '#338ced',
          success: '#0aac23',
          warning: '#fbb315',
          error: '#eb6263',
          info: '#338ced',
        },
      },
    },
  },
  defaults: {
    VBtn: { rounded: 'lg', variant: 'flat' },
    VTextField: { variant: 'outlined', density: 'comfortable', color: 'primary' },
    VSelect: { variant: 'outlined', density: 'compact', color: 'primary', hideDetails: true },
    VSwitch: { color: 'primary', inset: true, hideDetails: true },
    VCheckbox: { color: 'primary', density: 'compact', hideDetails: true },
    VCard: { rounded: 'xl', elevation: 0 },
    VTooltip: { location: 'top' },
  },
})

createApp(App).use(router).use(vuetify).mount('#app')
