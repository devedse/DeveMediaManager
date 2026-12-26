import { computed, ref, watch } from 'vue'

export type ThemeChoice = 'system' | 'light' | 'dark'

// In the browser and not on the server: it also counts before the login, and a phone may want something else than a TV.
const stored = localStorage.getItem('theme')
export const themeChoice = ref<ThemeChoice>(stored === 'light' || stored === 'dark' ? stored : 'system')
watch(themeChoice, (choice) => localStorage.setItem('theme', choice))

const media = matchMedia('(prefers-color-scheme: light)')
const isSystemLight = ref(media.matches)
media.addEventListener('change', () => (isSystemLight.value = media.matches))

export const themeName = computed(() => (themeChoice.value !== 'system' ? themeChoice.value : isSystemLight.value ? 'light' : 'dark'))

/** The colors of the parts that come from Vuetify. Everything else is in styles.css. */
export const themes = {
  dark: {
    dark: true,
    colors: {
      background: '#18181b',
      surface: '#26262a',
      'surface-light': '#323238',
      'surface-bright': '#3b3b42',
      'surface-variant': '#3f3f46',
      'on-surface-variant': '#f4f4f5',
      field: '#36363c',
      primary: '#bd590b',
      'on-primary': '#ffffff',
      accent: '#f7a440',
      mark: '#4a9af2',
      success: '#3ecf6e',
      warning: '#fbbf24',
      error: '#ff8080',
      danger: '#8f2320',
      'on-danger': '#ffffff',
      info: '#4a9af2',
    },
  },
  light: {
    dark: false,
    colors: {
      background: '#f3f3f5',
      surface: '#ffffff',
      'surface-light': '#f0f0f3',
      'surface-bright': '#ffffff',
      'surface-variant': '#3f3f46',
      'on-surface-variant': '#f4f4f5',
      field: '#ffffff',
      primary: '#bd590b',
      'on-primary': '#ffffff',
      accent: '#a84b06',
      mark: '#2f7dd6',
      success: '#15803d',
      warning: '#a15c00',
      error: '#c62828',
      danger: '#b3322f',
      'on-danger': '#ffffff',
      info: '#2f7dd6',
    },
  },
}
