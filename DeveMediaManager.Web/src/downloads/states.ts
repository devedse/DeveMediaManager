import { mdiAlertCircle, mdiCheckCircle, mdiCloseCircleOutline, mdiDownload, mdiPause, mdiUpload } from '@mdi/js'
import type { DownloadState } from '@/api'

export const stateText: Record<DownloadState, string> = { Downloading: 'Downloading', Paused: 'Paused', Seeding: 'Seeding', Finished: 'Finished', Failed: 'Failed', Removed: 'Removed' }
export const stateIcon: Record<DownloadState, { icon: string; color?: string }> = {
  Downloading: { icon: mdiDownload, color: 'info' },
  Paused: { icon: mdiPause },
  Seeding: { icon: mdiUpload, color: 'success' },
  Finished: { icon: mdiCheckCircle, color: 'success' },
  Failed: { icon: mdiAlertCircle, color: 'error' },
  Removed: { icon: mdiCloseCircleOutline },
}
