type RevisionTextPart = { text: string; changed: boolean };

const maximumComparisonCells = 256_000;

export function compareRevisionText(previous: string, current: string) {
  const before = previous.match(/\s+|\S+/g) ?? [];
  const after = current.match(/\s+|\S+/g) ?? [];
  const limit = Math.min(before.length, after.length);
  let start = 0;
  while (start < limit && before[start] === after[start]) start++;
  let tail = 0;
  while (tail < limit - start && before[before.length - tail - 1] === after[after.length - tail - 1]) tail++;

  const beforeEnd = before.length - tail;
  const afterEnd = after.length - tail;
  const rows = beforeEnd - start + 1;
  const columns = afterEnd - start + 1;
  const exact = rows === 1 || columns === 1 || rows * columns <= maximumComparisonCells;
  if (!exact) {
    const describe = (tokens: string[], end: number): RevisionTextPart[] => [
      { text: tokens.slice(0, start).join(""), changed: false },
      { text: tokens.slice(start, end).join(""), changed: true },
      { text: tokens.slice(end).join(""), changed: false },
    ];
    return { exact, earlier: describe(before, beforeEnd), later: describe(after, afterEnd) };
  }

  const annotate = (tokens: string[], end: number): RevisionTextPart[] =>
    tokens.map((text, index) => ({ text, changed: index >= start && index < end }));
  const earlier = annotate(before, beforeEnd);
  const later = annotate(after, afterEnd);
  if (rows === 1 || columns === 1) return { exact, earlier, later };

  // A matching word carries more weight than a matching space when aligning versions.
  const scores = new Uint32Array(rows * columns);
  for (let row = rows - 2; row >= 0; row--) {
    const token = before[start + row]!;
    const weight = /^\s/.test(token) ? 1 : 2;
    for (let column = columns - 2; column >= 0; column--) {
      const cell = row * columns + column;
      scores[cell] = token === after[start + column]
        ? weight + scores[cell + columns + 1]!
        : Math.max(scores[cell + columns]!, scores[cell + 1]!);
    }
  }

  let row = 0;
  let column = 0;
  while (row < rows - 1 && column < columns - 1) {
    const left = earlier[start + row]!;
    const right = later[start + column]!;
    const cell = row * columns + column;
    if (left.text === right.text) {
      left.changed = false;
      right.changed = false;
      row++;
      column++;
    } else if (scores[cell + columns]! >= scores[cell + 1]!) {
      row++;
    } else {
      column++;
    }
  }
  return { exact, earlier, later };
}
