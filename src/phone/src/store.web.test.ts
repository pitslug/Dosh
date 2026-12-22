import { lastBudget, rememberBudget, saveServer, savedServer } from './session';
import { chooseTheFullSite, read, remove, write } from './store';

// What the web version keeps in the browser (docs/SPEC.md 4.44): the last budget's id, and the choice between it and the website. Nothing else.
beforeEach(() => window.localStorage.clear());
afterEach(() => jest.restoreAllMocks());

describe('what the web version keeps', () => {
  it('is the last budget chosen, under its own key, and nothing else', async () => {
    await write('server', 'https://a.example');
    await write('trip', '{"server":"x","verifier":"y"}');
    await write('signedOut', '1');
    await rememberBudget('b-1');
    expect({ ...window.localStorage }).toEqual({ 'phone-last-budget': 'b-1' });
    expect(await lastBudget()).toBe('b-1');
    expect(await read('server')).toBeNull();
    expect(await read('signedOut')).toBeNull();
  });
  it('keeps no address, even when asked', async () => {
    await saveServer('https://a.example');
    expect(await savedServer()).toBeNull();
    expect(window.localStorage.length).toBe(0);
  });
  it('forgets the budget when told', async () => {
    await rememberBudget('b-1');
    await remove('budget');
    expect(await lastBudget()).toBeNull();
  });
  it('reads nothing, and fails nothing, where the browser keeps nothing', async () => {
    jest.spyOn(Storage.prototype, 'setItem').mockImplementation(() => { throw new Error('storage is off'); });
    jest.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('storage is off'); });
    await expect(rememberBudget('b-1')).resolves.toBeUndefined();
    expect(await lastBudget()).toBeNull();
    expect(() => chooseTheFullSite()).not.toThrow();
  });
  it('keeps the full-site choice through the website\'s own key', () => {
    chooseTheFullSite();
    expect(window.localStorage.getItem('phone-site')).toBe('full');
  });
});
