import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { SetupPicture } from './SetupPicture';

// The library that works out the squares is loaded only when a picture is drawn, so it can fail to load (SPEC 4.45).
vi.mock('lean-qr', () => { throw new Error('not loaded'); });
afterEach(cleanup);

it('says to type the setup key when the picture cannot be drawn', async () => {
  render(<SetupPicture uri="otpauth://totp/x" />);
  expect(await screen.findByText('The picture could not be drawn. Type the setup key into your app instead.')).toBeTruthy();
  expect(document.querySelector('.sf-qr')).toBeNull();
});
