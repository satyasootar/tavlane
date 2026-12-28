// Run: node --experimental-strip-types src/lib/board.test.ts
import assert from 'node:assert/strict'
import { add, archive, dayOf, hand, laneOf, LANES, move, next, play, pull, read, restore, sendBack, start, takeBack, yours } from './board.ts'

const ids = [1, 2, 3, 4, 5, 6, 7, 8].map((n) => `T-${n}`)
const project = {
  cards: ids.map((id) => ({ id, title: id, module: 'One', level: 1 })),
  notes: Object.fromEntries(ids.map((id) => [id, ['Note', 'a', 'b', 'c']])),
  adds: [{ id: 'T-20', title: 'More', module: 'One', level: 2, priority: 'Medium', day: 'Friday' }],
} as never
const adds = (project as { adds: never[] }).adds
const count = (board: ReturnType<typeof start>) => LANES.reduce((n, lane) => n + board.lanes[lane].length, 0)

// Left alone, the demo goes on for ever and never loses a card.
let board = start(project)
for (let i = 0; i < 500; i++) {
  const step = next(board, true, adds)
  assert.ok(step, `stuck after ${i}`)
  board = play(board, step)
  assert.equal(count(board), Object.keys(board.tasks).length)
  for (const id of board.lanes.doing) assert.ok(board.holder[id])
}

// With a person there, nothing is approved for them, and what they finished stays.
board = yours(move(start(project), 'you', 'T-1', 'done'), 'T-1')
for (let step; (step = next(board, false, adds)); ) board = play(board, step)
assert.deepEqual(board.lanes.done, ['T-1'])
assert.equal(board.lanes.review.length, 8)
for (let i = 0; i < 100; i++) board = play(board, next(board, true, adds)!)
assert.equal(laneOf(board, 'T-1'), 'done')

// A card in the person's hand is left alone.
board = start(project)
for (let i = 0; i < 12; i++) {
  const step = next(board, true, [], 'T-1')
  if (step) (assert.notEqual(step.id, 'T-1'), (board = play(board, step)))
}

board = sendBack(start(project), 'T-8')
assert.equal(board.holder['T-8'], 'claude')
assert.equal(board.ticked['T-8'].length, 2)
board = takeBack(hand(board, 'codex', 'T-1'), 'T-1')
assert.deepEqual([laneOf(board, 'T-1'), board.holder['T-1'], board.follow.codex], ['doing', undefined, null])
board = restore(archive(board, 'T-1'), 'T-1')
assert.equal(board.lanes.todo[0], 'T-1')
assert.equal(add(board, 'you', { ...board.tasks['T-1'], id: 'T-9' }, 'review').lanes.review.at(-1), 'T-9')

const got = read('Print the letters #issue 4 !high friday', ['Issue', 'Issue 4'])
assert.deepEqual([got.title, got.module, got.level, got.due], ['Print the letters', 'Issue 4', 3, 11])
assert.equal(read('Write the Monday report', []).due, undefined)
assert.equal(read('Ship #nope !high !low', []).title, 'Ship #nope !low')
assert.equal(read('#Blog', ['Blog']).title, '')
assert.deepEqual(['Dec 26', 'Jan 2', 'today', 'monday', 'dec 2', 'jan 40', ''].map(dayOf), [5, 12, 7, 14, undefined, undefined, undefined])
// A bar: its ends move one date and never pass each other, its middle moves both.
assert.deepEqual(pull(5, 7, -2, 14, 'start'), [3, 7])
assert.deepEqual(pull(5, 7, 9, 14, 'start'), [7, 7])
assert.deepEqual(pull(5, 7, -9, 14, 'due'), [5, 5])
assert.deepEqual(pull(5, 7, 9, 14, 'due'), [5, 13])
assert.deepEqual(pull(5, 7, 9, 14), [11, 13])
console.log('ok')
