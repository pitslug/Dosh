import { act, fireEvent, render, screen } from '@testing-library/react';
import { Pressable, Text, TextInput } from 'react-native';
import { resetBackForTests } from '../back';
import { keyboardOver, Sheet } from './Sheet';

// The keyboard on the web (docs/SPEC.md 4.44): the browser reports no keyboard, only how much of the page is still visible.
jest.mock('react-native-safe-area-context', () => ({ useSafeAreaInsets: () => ({ top: 0, right: 0, bottom: 12, left: 0 }) }));

type Heard = Record<string, () => void>;
function viewport(height: number) {
  const heard: Heard = {};
  const view = { height, offsetTop: 0, addEventListener: (k: string, f: () => void) => { heard[k] = f; }, removeEventListener: (k: string) => { delete heard[k]; } };
  Object.defineProperty(window, 'visualViewport', { value: view, configurable: true });
  Object.defineProperty(window, 'innerHeight', { value: 800, configurable: true });
  return { view, heard };
}
beforeEach(() => resetBackForTests());

describe('a sheet with the keyboard up on the web', () => {
  it('lifts itself by what the keyboard covers, and comes down when it goes', () => {
    const { view, heard } = viewport(500);
    render(<Sheet title="Note" onClose={() => undefined}><Text>Inside</Text></Sheet>);
    const sheet = screen.getByTestId('sheet');
    expect(sheet.style.paddingBottom).toBe('312px'); // the home bar's 12, and 300 of keyboard
    act(() => { view.height = 800; heard.resize!(); });
    expect(sheet.style.paddingBottom).toBe('12px');
  });
  it('keeps a tall sheet\'s height while the keyboard is up, so its room is not taken off twice', () => {
    viewport(500);
    render(<Sheet title="Payee" size="tall" onClose={() => undefined}><Text>Inside</Text></Sheet>);
    const sheet = screen.getByTestId('sheet');
    expect(sheet.style.height).toBe('720px'); // nine tenths of the page, not of what the keyboard leaves
    expect(sheet.style.maxHeight).toBe('736px');
    expect(sheet.style.paddingBottom).toBe('312px');
  });
  it('takes a page zoomed in with two fingers for no keyboard', () => {
    expect(keyboardOver({ height: 400, offsetTop: 0, scale: 2 }, 800)).toBe(0);
    expect(keyboardOver({ height: 500, offsetTop: 0, scale: 1 }, 800)).toBe(300);
  });
  it('follows the page scrolled under the keyboard', () => {
    expect(keyboardOver({ height: 500, offsetTop: 100 }, 800)).toBe(200);
    expect(keyboardOver({ height: 900, offsetTop: 0 }, 800)).toBe(0);
    expect(keyboardOver(null, 800)).toBe(0);
  });
});

describe('a sheet for a screen reader and a keyboard on the web', () => {
  const Page = ({ open, onClose = () => undefined, box = false }: { open: boolean; onClose?: () => void; box?: boolean }) => (
    <><Pressable accessibilityRole="button"><Text>Opener</Text></Pressable>{open && <Sheet title="Note" onClose={onClose}>{box && <TextInput autoFocus accessibilityLabel="Words" />}</Sheet>}</>);
  it('is a named dialog that holds the reader, and the shade behind it is no control', () => {
    viewport(800);
    render(<Page open />);
    const dialog = screen.getByRole('dialog', { name: 'Note' });
    expect(dialog.getAttribute('aria-modal')).toBe('true');
    const veil = screen.getByTestId('veil');
    expect(veil.getAttribute('aria-hidden')).toBe('true');
    expect(veil.getAttribute('tabindex')).toBe('-1');
  });
  it('takes the focus as it opens and gives it back as it closes', () => {
    viewport(800);
    const { rerender } = render(<Page open={false} />);
    const opener = screen.getByRole('button', { name: 'Opener' });
    opener.focus();
    rerender(<Page open />);
    expect(document.activeElement).toBe(screen.getByRole('dialog'));
    rerender(<Page open={false} />);
    expect(document.activeElement).toBe(opener);
  });
  it('leaves the focus in a box of its own that asked for it', () => {
    viewport(800);
    render(<Page open box />);
    expect(document.activeElement).toBe(screen.getByLabelText('Words'));
  });
  it('closes on Escape', () => {
    viewport(800);
    const onClose = jest.fn();
    render(<Page open onClose={onClose} />);
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
