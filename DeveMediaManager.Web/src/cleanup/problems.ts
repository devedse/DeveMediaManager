import type { HiddenFolder } from '@/api'
import { plural } from '@/format'

const FOLDERS = ' See Settings, Folders.'

/** The activity says where to look. A page has a button for that. */
export function splitProblem(problem: string) {
  const isAboutFolders = problem.endsWith(FOLDERS)
  return { text: isAboutFolders ? problem.slice(0, -FOLDERS.length) : problem, isAboutFolders }
}

const list = (names: string[]) => (names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names.at(-1)}` : (names[0] ?? ''))

/** What is wrong with a folder that the app can't see, and what someone can do about it. */
export function explainHidden({ folder, because, services, titles, libraries }: HiddenFolder) {
  const who = list(services)
  const has = services.length > 1 ? 'have' : 'has'
  const what = who === '' ? 'No service knows what is in it.' : `${who} ${has} ${plural(titles, 'title')} there${libraries.length ? `, in ${libraries.length > 1 ? 'the libraries' : 'the library'} ${list(libraries)}` : ''}.`
  if (because === 'NotAllowed') return { title: folder!, what, reason: 'This app may not look in it.', solution: 'Give the user that this container runs as permission to read that folder and everything in it.' }
  if (because === 'NotThere') return { title: folder!, what, reason: "It isn't in the media folder, or it is empty.", solution: `When ${who} gets it from another disk or volume, add that to this container as well. When you removed it, let ${who} look at its folders again.` }
  return { title: folder ?? `The files of ${who}`, what: folder ? what : `${who} ${has} ${plural(titles, 'title')}.`, reason: "None of them were found in the media folder.", solution: `When they are there, choose the folder of ${who} below.` }
}
