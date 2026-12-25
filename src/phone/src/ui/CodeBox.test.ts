import { codeAfter } from './CodeBox';

// docs/SPEC.md 4.45, "The code box": what the box holds after a change, whoever wrote it.
describe('the code after a change', () => {
  it.each([
    ['a digit typed', '12', '123', '123'],
    ['Backspace', '123', '12', '12'],
    ['a letter, dropped', '12', '12x', '12'],
    ['a seventh digit, dropped', '123456', '1234567', '123456'],
    ['a pasted code with its space', '', '123 456', '123456'],
    ['a code in the words it came in', '', 'Your code: 123456.', '123456'],
    ['a whole code filled in over an old one', '111111', '987654', '987654'],
    ['a whole code pasted after part of one', '12', '12987654', '987654'],
    ['the same digits pasted after part of them', '123', '123123456', '123456'],
    ['a whole code pasted after a whole one', '111111', '111111123456', '123456'],
    ['a whole code pasted in the middle', '1234', '1298765434', '987654'],
    ['part of a code pasted', '12', '12345', '12345'],
    ['everything taken out', '123456', '', ''],
  ])('%s', (_, old, text, now) => expect(codeAfter(text, old)).toBe(now));
});
