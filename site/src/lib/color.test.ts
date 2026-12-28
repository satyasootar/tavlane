// Run: node --experimental-strip-types src/lib/color.test.ts
import assert from 'node:assert/strict'
import { toHex, toHsb } from './color.ts'

for (const hex of ['#2f49f5', '#b25cff', '#ff9466', '#0e8f6e', '#3fd0c9', '#e8f26b', '#c2456b', '#000000', '#ffffff', '#808080'])
  assert.equal(toHex(toHsb(hex)), hex)
assert.equal(toHex([1 / 3, 1, 1]), '#00ff00')
console.log('ok')
