import { mdiAlertCircle, mdiCheckCircle, mdiCircleOutline } from '@mdi/js'
import type { Connection } from '@/api'
import { plural } from '@/format'

/** What is wrong with a server right now, or null when it works. */
export const problemOf = (connection: Connection) => (connection.checkSucceeded === false ? connection.checkMessage : connection.syncProblem)

/** The state of all servers of one service in a few words. */
export function describeServers(connections: Connection[]) {
  if (connections.length === 0) return { icon: mdiCircleOutline, color: undefined, text: 'Not set up' }
  const broken = connections.filter((connection) => problemOf(connection) !== null).length
  if (broken === 0) return { icon: mdiCheckCircle, color: 'success', text: connections.length === 1 ? 'Connected' : plural(connections.length, 'server') }
  return { icon: mdiAlertCircle, color: 'error', text: connections.length === 1 ? 'Not working' : `${broken} of ${connections.length} servers not working` }
}
