import { mdiAlertDecagramOutline, mdiCheckCircleOutline, mdiCloseCircleOutline, mdiHelpCircleOutline, mdiLinkVariantOff, mdiProgressClock, mdiTrayAlert } from '@mdi/js'
import type { Leftover, LeftoverReason } from '@/api'

export const reasons: { key: LeftoverReason; title: string; text: string; icon: string; color?: string }[] = [
  { key: 'Suspicious', title: 'Suspicious', text: 'Requested by Radarr or Sonarr, but contains an executable, such as an .exe file. Movies and episodes never do.', icon: mdiAlertDecagramOutline, color: 'warning' },
  { key: 'Failed', title: 'Failed downloads', text: 'Files that failed downloads left on the disk.', icon: mdiCloseCircleOutline },
  { key: 'Imported', title: 'Already imported', text: 'Already in your library. These files were left in the download folder after importing.', icon: mdiCheckCircleOutline },
  { key: 'WithoutTorrent', title: 'Without a torrent', text: 'In a torrent folder, but not part of any torrent. This happens when a torrent was removed without its files, or when its files were unpacked: a torrent client only deletes the files that it downloaded.', icon: mdiLinkVariantOff },
  { key: 'NeverImported', title: 'Never imported', text: 'Downloaded, but never imported into your library. Check these before you remove them.', icon: mdiTrayAlert },
  { key: 'Unknown', title: 'Unknown', text: 'In a download folder, but your download client, Radarr and Sonarr have no record of it. For example a manual download, or one that was deleted from their history.', icon: mdiHelpCircleOutline },
  { key: 'Busy', title: 'In progress', text: 'Still downloading, unpacking or waiting to be imported. These are never removed.', icon: mdiProgressClock },
]

export const reasonOf = (key: LeftoverReason) => reasons.find((reason) => reason.key === key)!

/** What nobody recorded as imported, and of which at least one file is in no other place. */
export const mayBeOnlyCopy = (leftover: Leftover) => ['NeverImported', 'WithoutTorrent', 'Unknown'].includes(leftover.reason) && leftover.freesBytes > 0
