import type { HiddenFolder } from '@/api'
import { plural } from '@/format'

const FOLDERS = ' See Settings, Folders.'

/** The activity says where to look. A page has a button for that. The odd parts are paths, which are easier to read in one piece. */
export function splitProblem(problem: string) {
  const isAboutFolders = problem.endsWith(FOLDERS)
  return { parts: (isAboutFolders ? problem.slice(0, -FOLDERS.length) : problem).split(/(\/[^\s,]*[^\s,.])/), isAboutFolders }
}

export const listOf = (names: string[]) => (names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : (names[0] ?? ''))

/** What is wrong, and what someone can do about it. */
function explain(because: HiddenFolder['because'], isOne: boolean, who: string) {
  const it = isOne ? 'it' : 'them'
  const scan = `Did you remove what was in ${it}? Then let ${who} look at its folders again.`
  switch (because) {
    case 'NotAllowed': return { title: `This app may not look in ${isOne ? 'this folder' : 'these folders'}`, solution: `Give the user that this container runs as permission to read ${isOne ? 'this folder' : 'these folders'} and everything in ${it}.` }
    case 'Empty': return { title: `${isOne ? 'This folder is' : 'These folders are'} empty here`, solution: `Then ${who} probably gets ${it} from another disk or volume. Look at the volumes of ${who}, and add the same ones to this container. ${scan}` }
    case 'NotThere': return { title: `${isOne ? "This folder isn't" : "These folders aren't"} in the media folder`, solution: `Look at the volumes of ${who}: when ${isOne ? 'it comes' : 'they come'} from another disk or volume, add that to this container as well. ${scan}` }
    case 'NotFound': return { title: `The files of ${who} can't be found`, solution: `When they are in the media folder, choose the folder of ${who} below.` }
  }
}

/** The folders that the app can't see. What is wrong is mostly the same for all of them, so that is there once. */
export function groupHidden(folders: HiddenFolder[]) {
  return (['NotAllowed', 'Empty', 'NotThere', 'NotFound'] as const).map((because) => ({ because, folders: folders.filter((folder) => folder.because === because) })).filter((group) => group.folders.length > 0).map(({ because, folders: list }) => ({
    because,
    ...explain(because, list.length === 1, listOf([...new Set(list.flatMap((folder) => folder.services))]) || 'the service'),
    folders: list.map(({ folder, services, titles, libraries }) => ({
      name: folder ?? 'All of its folders',
      detail: services.length === 0 ? 'No service knows what is in it' : `${plural(titles, 'title')} of ${listOf(services)}${libraries.length ? `, in ${listOf(libraries)}` : ''}`,
    })),
  }))
}
