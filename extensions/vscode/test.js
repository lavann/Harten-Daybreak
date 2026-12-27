'use strict';

const { test } = require('node:test');
const assert = require('node:assert/strict');
const { setTimeout: wait } = require('node:timers/promises');
const { observe } = require('./extension');

function fixture() {
  const callbacks = {}, writes = [], context = { subscriptions: [] };
  const bind = name => cb => { callbacks[name] = cb; return { dispose() {} }; };
  const api = {
    tasks: {
      taskExecutions: [], onDidStartTask: bind('run'), onDidEndTask: bind('stop'),
      onDidEndTaskProcess: bind('result')
    },
    debug: { onDidStartDebugSession: bind('debug'), onDidTerminateDebugSession: bind('end') },
    window: { state: { focused: false }, onDidChangeWindowState: bind('changed') }
  };
  const finish = observe(api, context, 'ws-' + 'a'.repeat(32),
    async value => { writes.push(JSON.parse(value)); }, () => 2000000000000);
  return { callbacks, writes, finish, api, latest: () => writes.at(-1) };
}

test('task/debug lifecycle, privacy and overlapping processes', async t => {
  const f = fixture();
  t.after(f.finish);
  const first = { task: { name: 'private command', command: 'private path' } };
  const second = { task: { name: 'private task' } };
  const { run, stop, result, debug, end, changed } = f.callbacks;
  run({ execution: first });
  run({ execution: second });
  run({ execution: first });
  debug({ id: 'private session' });
  await wait(0);
  assert.equal(f.latest().tasks, 2);
  assert.equal(f.latest().debug, 1);
  stop({ execution: first });
  result({ execution: first, exitCode: 0 });
  result({ execution: second, exitCode: 1 });
  stop({ execution: second });
  end({ id: 'private session' });
  await wait(0);
  assert.equal(f.latest().tasks, 0);
  assert.equal(f.latest().debug, 0);
  const expected = ['ready', 'task-start', 'task-start', 'debug-start', 'task-ok', 'task-error', 'debug-stop'];
  assert.deepEqual(f.latest().events.map(e => e.kind), expected);
  assert.equal(new Set(f.latest().events.map(e => e.at)).size, expected.length);
  assert.equal(JSON.stringify(f.writes).includes('private'), false);
  f.api.window.state.focused = true;
  changed();
  await wait(0);
  assert.ok(f.latest().focused);
  assert.deepEqual(f.latest().events.map(e => e.kind), expected);
});

test('stopped task without an exit code never claims success', async t => {
  const f = fixture();
  t.after(f.finish);
  const task = { execution: {} };
  f.callbacks.run(task);
  f.callbacks.stop(task);
  await wait(300);
  assert.equal(f.latest().events.at(-1).kind, 'task-stop');
  assert.equal(f.latest().tasks, 0);
});

test('bounded event buffer, coalescing and clean shutdown', async () => {
  const f = fixture();
  for (let i = 0; i < 60; i++) {
    const task = { execution: {} };
    f.callbacks.run(task);
    f.callbacks.result({ ...task, exitCode: 0 });
  }
  await f.finish();
  assert.equal(f.writes.length, 1);
  assert.equal(f.latest().events.length, 48);
  assert.ok(f.latest().closed);
  assert.equal(f.latest().tasks, 0);
});
