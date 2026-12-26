// The part of the lab that plays "the internet": a web server with the .torrent and .nzb files, and a news server that
// has the articles those .nzb files ask for. lab.mjs starts it in a container. An article is called
// <part>.<path of the file in base64url>@lab, and every article of a file that doesn't exist is missing.
import { closeSync, createReadStream, existsSync, openSync, readSync, statSync } from 'node:fs'
import { createServer } from 'node:http'
import { createServer as createTcpServer } from 'node:net'
import { join, normalize } from 'node:path'
import { crc32 } from 'node:zlib'

const root = '/files'
export const PART = 400_000

function encode(data) {
  const out = []
  let line = 0
  for (const byte of data) {
    const value = (byte + 42) & 255
    // The dot is special at the start of a line in the protocol, the others are in yEnc itself.
    if (value === 0 || value === 10 || value === 13 || value === 61 || (value === 46 && line === 0)) {
      out.push(61, (value + 64) & 255)
      line++
    } else out.push(value)
    if (++line >= 128) {
      out.push(13, 10)
      line = 0
    }
  }
  return Buffer.from(out)
}

function article(id) {
  const [, part, encoded] = /^(\d+)\.([\w-]+)@lab$/.exec(id) ?? []
  const file = encoded && join(root, normalize(`/${Buffer.from(encoded, 'base64url')}`))
  if (!file || !existsSync(file)) return null
  const size = statSync(file).size
  const start = (part - 1) * PART
  const data = Buffer.alloc(Math.max(0, Math.min(PART, size - start)))
  const handle = openSync(file, 'r')
  readSync(handle, data, 0, data.length, start)
  closeSync(handle)
  return Buffer.concat([
    Buffer.from(`=ybegin part=${part} total=${Math.ceil(size / PART)} line=128 size=${size} name=${file.split('/').at(-1)}\r\n=ypart begin=${start + 1} end=${start + data.length}\r\n`),
    encode(data),
    Buffer.from(`\r\n=yend size=${data.length} part=${part} pcrc32=${crc32(data).toString(16).padStart(8, '0')}\r\n.\r\n`),
  ])
}

if (process.argv[2] === 'serve') {
  createServer((request, response) => {
    const file = join(root, normalize(decodeURIComponent(new URL(request.url, 'http://lab').pathname)))
    if (!existsSync(file) || !statSync(file).isFile()) return response.writeHead(404).end()
    response.writeHead(200, { 'Content-Type': file.endsWith('.nzb') ? 'application/x-nzb' : 'application/x-bittorrent', 'Content-Length': statSync(file).size })
    createReadStream(file).pipe(response)
  }).listen(80)

  createTcpServer((socket) => {
    socket.on('error', () => {})
    socket.write('200 lab\r\n')
    let rest = ''
    socket.on('data', (chunk) => {
      const lines = (rest + chunk.toString('latin1')).split('\r\n')
      rest = lines.pop()
      for (const line of lines) {
        const command = line.toUpperCase()
        const id = /<(.+)>/.exec(line)?.[1]
        if (command.startsWith('AUTHINFO USER')) socket.write('381 password\r\n')
        else if (command.startsWith('AUTHINFO')) socket.write('281 ok\r\n')
        else if (command.startsWith('GROUP')) socket.write('211 1 1 1 lab\r\n')
        else if (command.startsWith('QUIT')) socket.end('205 bye\r\n')
        else if (id && /^(BODY|ARTICLE|STAT|HEAD)/.test(command)) {
          const body = article(id)
          if (!body) socket.write('430 no such article\r\n')
          else if (command.startsWith('STAT')) socket.write(`223 0 <${id}>\r\n`)
          else {
            socket.write(command.startsWith('BODY') ? `222 0 <${id}>\r\n` : `220 0 <${id}>\r\nMessage-ID: <${id}>\r\nSubject: lab\r\n\r\n`)
            socket.write(body)
          }
        } else socket.write('200 ok\r\n')
      }
    })
  }).listen(119)
}
