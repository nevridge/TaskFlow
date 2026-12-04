/// <reference types="node" />
import { describe, it, expect } from 'vitest'
import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

// The web images build with TaskFlow.Web/ as their context, so the root .dockerignore does not apply.
const read = (name: string) => readFileSync(fileURLToPath(new URL(name, import.meta.url)), 'utf-8')

const entries = read('../.dockerignore')
  .split(/\r?\n/)
  .map((line) => line.trim())
  .filter((line) => line && !line.startsWith('#'))

describe('web .dockerignore', () => {
  it.each(['node_modules', 'dist', 'coverage'])('keeps the host %s folder out of the build context', (folder) => {
    expect(entries).toContain(folder)
  })

  it.each(['certs', '.env.production'])('leaves %s in the build context', (path) => {
    expect(entries).not.toContain(path)
  })
})
