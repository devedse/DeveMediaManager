<script setup lang="ts">
import { mdiArrowDownBold, mdiChartBar, mdiHeart, mdiMovieOpen, mdiPlay, mdiPuzzle, mdiTelevision, mdiTrayArrowDown } from '@mdi/js'

/** Our own icons rather than the logos of the services. A service without one here gets a general icon. */
defineProps<{ type: string; muted?: boolean }>()

const icons: Record<string, { icon: string; color: string }> = {
  plex: { icon: mdiPlay, color: '#d99a0b' },
  radarr: { icon: mdiMovieOpen, color: '#c98a12' },
  sonarr: { icon: mdiTelevision, color: '#1f8fd1' },
  tautulli: { icon: mdiChartBar, color: '#c9742c' },
  seerr: { icon: mdiHeart, color: '#7a5af0' },
  qbittorrent: { icon: mdiArrowDownBold, color: '#3f7fd9' },
  nzbget: { icon: mdiTrayArrowDown, color: '#2f9e55' },
}
</script>

<template>
  <span class="service-icon" :class="{ muted }" :style="{ background: icons[type]?.color ?? '#5b6675' }"><v-icon :icon="icons[type]?.icon ?? mdiPuzzle" size="24" color="white" /></span>
</template>

<style scoped>
.service-icon {
  align-items: center;
  border-radius: 13px;
  display: flex;
  flex: none;
  height: 46px;
  justify-content: center;
  width: 46px;
}

.muted {
  filter: saturate(0.25) brightness(0.7);
}
</style>
