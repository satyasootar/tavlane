// The docs page as Markdown, for AI tools: /docs.md, and /llms.txt that points to it. Made from docs.html, so there is one text.
import { readFileSync } from 'node:fs'
import type { Plugin } from 'vite'

const SITE = 'https://tavlaneapp.vercel.app'
const text = (html: string) =>
  html.replace(/<[^>]+>/g, '').replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&amp;/g, '&')

/** What is inside a line: code, keys, bold, and links with their whole address. */
const inline = (html: string) =>
  text(
    html
      .replace(/<code>(.*?)<\/code>/gs, '`$1`')
      .replace(/<\/kbd> <kbd>/g, '+')
      .replace(/<kbd>(.*?)<\/kbd>/gs, '$1')
      .replace(/<strong>(.*?)<\/strong>/gs, '**$1**')
      .replace(/<a\b[^>]*?href="([^"]*)"[^>]*>(.*?)<\/a>/gs, (_, to: string, said: string) =>
        `[${said}](${to.startsWith('#') ? `${SITE}/docs${to}` : to.replace(/^\.\//, `${SITE}/`).replace(/\.html$/, '')})`),
  ).trim()

// Keep quoted warnings and the paragraphs that follow them inside their numbered step.
function listItem(item: string, marker: string) {
  const blocks = item.split(/<blockquote>(.*?)<\/blockquote>/gs).map((part, i) =>
    i % 2 ? inline(part).replace(/^/gm, '> ') : inline(part),
  )
  const indent = ' '.repeat(marker.length + 1)
  return `${marker} ${blocks.filter(Boolean).join('\n\n').replace(/\n(?=.)/g, '\n' + indent)}`
}

export function markdown(page: string) {
  const main = page.match(/<main>(.*)<\/main>/s)![1].replace(/<(div|p)[^>]*data-page-only.*?<\/\1>/gs, '')
  const out = ['# Tavlane docs', `From ${SITE}/docs`]
  for (const [, tag, body] of main.matchAll(/<(h[1-4]|p|pre|ul|ol|table)\b[^>]*>(.*?)<\/\1>/gs)) {
    if (tag[0] === 'h') out.push(`${'#'.repeat(+tag[1])} ${inline(body)}`)
    else if (tag === 'p') out.push(inline(body))
    else if (tag === 'pre') out.push('```\n' + text(body) + '\n```')
    else if (tag === 'table') {
      const rows = [...body.matchAll(/<tr>(.*?)<\/tr>/gs)].map(([, row]) =>
        `| ${[...row.matchAll(/<t[hd]>(.*?)<\/t[hd]>/gs)].map(([, cell]) => inline(cell).replace(/\|/g, '\\|')).join(' | ')} |`)
      rows.splice(1, 0, rows[0].replace(/[^|]+/g, ' --- '))
      out.push(rows.join('\n'))
    } else out.push([...body.matchAll(/<li>(.*?)<\/li>/gs)].map(([, item], i) => listItem(item, tag === 'ol' ? `${i + 1}.` : '-')).join('\n'))
  }
  return out.join('\n\n') + '\n'
}

const LLMS = `# Tavlane

> A project manager for one person and their AI agents. A free, open source app for Windows, Linux, and macOS. Projects stay in one file on the computer. Agents use it through the \`tavlane\` command or its MCP server.

- [Docs](${SITE}/docs.md): install it, connect an agent, use the app, the command, and troubleshooting, in one page
- [Guide for agents](https://raw.githubusercontent.com/satyasootar/tavlane/main/AGENTS.md): every command, MCP tool, and option
- [Privacy](https://raw.githubusercontent.com/satyasootar/tavlane/main/PRIVACY.md): what is kept where, and when the app goes online
`

export const docsForAI = (): Plugin => {
  const files: Record<string, () => string> = {
    'docs.md': () => markdown(readFileSync(new URL('./docs.html', import.meta.url), 'utf8').replace(/\r/g, '')),
    'llms.txt': () => LLMS,
  }
  return {
    name: 'docs-for-ai',
    configureServer: (server) => {
      for (const name in files)
        server.middlewares.use(`/${name}`, (_, res) => res.setHeader('Content-Type', 'text/plain; charset=utf-8').end(files[name]()))
    },
    generateBundle() {
      for (const name in files) this.emitFile({ type: 'asset', fileName: name, source: files[name]() })
    },
  }
}
