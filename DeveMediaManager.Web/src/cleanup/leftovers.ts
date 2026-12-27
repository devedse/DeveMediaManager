import { mdiAlertDecagramOutline, mdiCheckCircleOutline, mdiCloseCircleOutline, mdiHelpCircleOutline, mdiLinkVariantOff, mdiProgressClock, mdiTrayAlert } from '@mdi/js'
import type { LeftoverReason } from '@/api'

export const reasons: { key: LeftoverReason; title: string; text: string; icon: string; color?: string }[] = [
  { key: 'Suspicious', title: 'Suspicious', text: 'Radarr or Sonarr asked for it, and there is a program in it, like an .exe. A movie or series never has that.', icon: mdiAlertDecagramOutline, color: 'warning' },
  { key: 'Failed', title: 'Failed downloads', text: 'The download failed, and this is what it left.', icon: mdiCloseCircleOutline },
  { key: 'Imported', title: 'Already imported', text: 'It is in your library, and this stayed behind.', icon: mdiCheckCircleOutline },
  { key: 'WithoutTorrent', title: 'Without a torrent', text: 'Files in the folders of your torrents that no torrent has. Look at these before you let them go.', icon: mdiLinkVariantOff },
  { key: 'NeverImported', title: 'Never imported', text: 'It was downloaded and never got into your library. It can be the only copy.', icon: mdiTrayAlert },
  { key: 'Unknown', title: 'Unknown', text: 'No service knows what it is.', icon: mdiHelpCircleOutline },
  { key: 'Busy', title: 'Still busy', text: 'It is still downloading, unpacking or waiting. This always stays.', icon: mdiProgressClock },
]

export const reasonOf = (key: LeftoverReason) => reasons.find((reason) => reason.key === key)!
