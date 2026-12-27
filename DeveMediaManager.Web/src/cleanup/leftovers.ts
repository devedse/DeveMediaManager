import { mdiAlertDecagramOutline, mdiCheckCircleOutline, mdiCloseCircleOutline, mdiHelpCircleOutline, mdiLinkVariantOff, mdiProgressClock, mdiTrayAlert } from '@mdi/js'
import type { LeftoverReason } from '@/api'

export const reasons: { key: LeftoverReason; title: string; text: string; icon: string; color?: string }[] = [
  { key: 'Suspicious', title: 'Suspicious', text: 'Requested by Radarr or Sonarr, but contains an executable, such as an .exe file. Movies and episodes never do.', icon: mdiAlertDecagramOutline, color: 'warning' },
  { key: 'Failed', title: 'Failed downloads', text: 'Files that failed downloads left on the disk.', icon: mdiCloseCircleOutline },
  { key: 'Imported', title: 'Already imported', text: 'Already in your library. These files were left in the download folder after importing.', icon: mdiCheckCircleOutline },
  { key: 'WithoutTorrent', title: 'Without a torrent', text: 'In a torrent folder, but not part of any torrent. Check these before you remove them.', icon: mdiLinkVariantOff },
  { key: 'NeverImported', title: 'Never imported', text: 'Downloaded, but never imported into your library. This may be your only copy.', icon: mdiTrayAlert },
  { key: 'Unknown', title: 'Unknown', text: 'None of your services know these files.', icon: mdiHelpCircleOutline },
  { key: 'Busy', title: 'In progress', text: 'Still downloading, unpacking or waiting to be imported. These are never removed.', icon: mdiProgressClock },
]

export const reasonOf = (key: LeftoverReason) => reasons.find((reason) => reason.key === key)!
