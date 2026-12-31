'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const window = {};
for (const file of ['seat-validator.js', 'seat-groups.js']) {
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, '../wwwroot/js', file), 'utf8'), {window, Set});
}

function setup(count = 8, cols = 8, override = {}) {
    const seats = Array.from({length: 2 * cols}, (_, index) => {
        const id = index + 1;
        return {
            seatId: id, seatNumber: (id <= cols ? 'A' : 'B') + (index % cols + 1),
            rowIndex: Math.floor(index / cols) + 1, colIndex: index % cols + 1,
            status: 'Active', seatType: 'Standard', isBooked: false, ...override[id]
        };
    });
    const selection = new window.CinemaSeatGroups(seats, 8);
    selection.setTarget(count);
    return selection;
}

test('The initial split stays within the party size and supports both orders for five people', () => {
    for (const [count, first] of [0, 1, 2, 3, 4, 2, 3, 3, 4].entries()) {
        const s = setup(count, 10);
        assert.equal(s.size, first);
        if (!count) assert(s.toggle(1).errorMessage);
        while (s.remaining) assert(s.toggle(s.ids.size + 1).block);
        assert.equal(s.ids.size, count);
        assert.equal(s.size, 0);
        assert(s.toggle(9).errorMessage);
    }
    const s = setup(5);
    assert.deepEqual([...s.sizes], [2, 3]);
    s.preferred = 3;
    const preview = s.preview(1);
    assert.equal(s.ids.size, 0);
    assert.deepEqual([...preview.block].map(x => x.seatId), [1, 2, 3]);
    s.toggle(1);
    assert.equal(s.size, 2);
    s.toggle(8);
    assert.deepEqual([...s.ids], [1, 2, 3, 7, 8]);
    s.toggle(2);
    assert.deepEqual([...s.ids], [7, 8]);
    assert.equal(s.size, 3);
});

test('Groups do not cross a row, a gap, maintenance, a sold seat or a different ticket class', () => {
    const blockers = [{isBooked: true}, {status: 'Maintenance'}, {seatType: 'VIP'}, {colIndex: 12}];
    for (const blocker of blockers) {
        const s = setup(3, 8, {3: blocker});
        assert(s.toggle(1).errorMessage);
        assert.equal(s.ids.size, 0);
        s.toggle(8);
        assert.deepEqual([...s.ids], [6, 7, 8]);
    }
});

test('Prefer a valid block and block final selections that would strand a single seat', () => {
    const s = setup(2);
    s.toggle(2);
    assert.deepEqual([...s.ids], [1, 2]);
    const small = setup(2, 3);
    assert(small.toggle(2).errorMessage);
    assert.equal(small.ids.size, 0);
    const seven = setup(7, 8);
    seven.toggle(1);
    assert(seven.toggle(4).errorMessage);
    assert.equal(seven.ids.size, 3);
    seven.toggle(9);
    assert.equal(seven.ids.size, 7);
    const gap = setup(5, 8);
    gap.toggle(1);
    assert(gap.toggle(6).block);
    assert.equal(gap.ids.size, 5);
});

test('Couples must be whole, including in manual mode', () => {
    const pair = {seatType: 'Couple', coupleGroupId: 'P'};
    const s = setup(5, 8, {1: pair, 2: pair});
    s.preferred = 3;
    assert(s.toggle(1).errorMessage);
    s.single = true;
    s.toggle(2);
    assert.deepEqual([...s.ids], [1, 2]);
    s.toggle(1);
    assert.equal(s.ids.size, 0);
    s.setTarget(1);
    assert(s.toggle(1).errorMessage);
    const broken = setup(2, 8, {1: pair, 2: {...pair, isBooked: true}});
    assert(broken.toggle(1).errorMessage);
});

test('Changing quantities and live updates never leave a partial group selected', () => {
    const s = setup(5);
    s.toggle(1);
    s.toggle(9);
    assert(s.updateAvailability([10], 'Pending'));
    assert.deepEqual([...s.ids], [1, 2]);
    assert(s.toggle(9).errorMessage);
    s.updateAvailability([10], 'Available');
    s.toggle(9);
    assert.equal(s.ids.size, 5);
    assert.equal(s.setTarget(9), false);
    assert.equal(s.target, 5);
    assert(s.setTarget(2));
    assert.equal(s.ids.size, 0);
    s.single = true;
    s.toggle(1);
    s.toggle(8);
    assert.deepEqual([...s.ids], [1, 8]);
    s.clear();
    assert.equal(s.ids.size, 0);
});
