import type { HiddenFolder } from '@/api'
import { plural } from '@/format'

const FOLDERS = ' Check Settings > Folders.'

/** The activity says where to look. A page has a button for that. The odd parts are paths, which are easier to read in one piece. */
export function splitProblem(problem: string) {
  const isAboutFolders = problem.endsWith(FOLDERS)
  return { parts: (isAboutFolders ? problem.slice(0, -FOLDERS.length) : problem).split(/(\/[^\s,]*[^\s,.])/), isAboutFolders }
}

export const listOf = (names: string[]) => (names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : (names[0] ?? ''))

/** What is wrong, and what someone can do about it. */
function explain(because: HiddenFolder['because'], isOne: boolean, who: string) {
  const it = isOne ? 'it' : 'them'
  const scan = `If you deleted these files, run a library scan in ${who}.`
  switch (because) {
    case 'NotAllowed': return { title: `No permission to read ${isOne ? 'this folder' : 'these folders'}`, solution: `Make sure the user running DeveMediaManager can read ${isOne ? 'this folder' : 'these folders'}, including everything in ${it}.` }
    case 'Empty': return { title: `${isOne ? 'This folder is' : 'These folders are'} empty inside the container`, solution: `${who} probably mounts ${it} from another disk or volume. Check the volumes of ${who} and add the same ones to this container. ${scan}` }
    case 'NotThere': return { title: `${isOne ? "This folder doesn't" : "These folders don't"} exist in the media folder`, solution: `Check the volumes of ${who}. If ${isOne ? 'it is' : 'they are'} on another disk or volume, add that to this container as well. ${scan}` }
    case 'NotFound': return { title: `Unable to find the files of ${who}`, solution: `If they are in the media folder, set the folder mapping of ${who} below.` }
  }
}

/** The folders that the app can't see. What is wrong is mostly the same for all of them, so that is there once. */
export function groupHidden(folders: HiddenFolder[]) {
  return (['NotAllowed', 'Empty', 'NotThere', 'NotFound'] as const).map((because) => ({ because, folders: folders.filter((folder) => folder.because === because) })).filter((group) => group.folders.length > 0).map(({ because, folders: list }) => ({
    because,
    ...explain(because, list.length === 1, listOf([...new Set(list.flatMap((folder) => folder.services))]) || 'the service'),
    folders: list.map(({ folder, services, titles, libraries }) => ({
      name: folder ?? 'All folders',
      detail: services.length === 0 ? 'Not used by any service' : `${plural(titles, 'title')} in ${listOf(services)}${libraries.length ? ` (${listOf(libraries)})` : ''}`,
    })),
  }))
}
