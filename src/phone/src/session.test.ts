import { ApiError } from '../../web/src/api/api';
import { wasRefused } from './refused';
import { ANSWER_WITHIN_MS, apiFor } from './session';

jest.mock('expo-secure-store', () => ({}));
jest.mock('expo-crypto', () => ({}));

/** A request whose first lines come and whose body never ends, as a phone losing its signal part-way gives. */
const stalled = () => ({ ok: true, status: 200, headers: new Headers(), text: () => new Promise<string>(() => undefined) }) as Response;

describe('asking the server', () => {
  afterEach(() => jest.useRealTimers());
  it.each([['never begins', () => new Promise<Response>(() => undefined)], ['stops part-way', async () => stalled()]])('gives up on an answer that %s, after 20 seconds and not before', async (_, answer) => {
    jest.useFakeTimers();
    let signal: AbortSignal | null | undefined;
    global.fetch = jest.fn((_input: unknown, init?: RequestInit) => { signal = init?.signal; return answer(); }) as typeof fetch;
    const ended = jest.fn();
    void apiFor('https://a.example').getAuthConfig().then(() => ended('answered'), (e: unknown) => ended(e));
    await jest.advanceTimersByTimeAsync(ANSWER_WITHIN_MS - 1);
    expect(ended).not.toHaveBeenCalled();
    await jest.advanceTimersByTimeAsync(2);
    expect(ended).toHaveBeenCalledTimes(1);
    expect(ended.mock.calls[0]![0]).toBeInstanceOf(Error);
    expect(wasRefused(ended.mock.calls[0]![0])).toBe(false);
    expect(signal?.aborted).toBe(true);
  });
  it('hands on a whole answer as it came: words, a refusal\'s problem, and no body at all', async () => {
    const answers = [new Response('{"a":1}', { status: 200 }), new Response('{"detail":"No.","code":"x"}', { status: 409, headers: { 'Content-Type': 'application/json' } }), new Response(null, { status: 204 })];
    global.fetch = jest.fn(async () => answers.shift()!) as typeof fetch;
    const api = apiFor('https://a.example');
    expect(await api.getAuthConfig()).toEqual({ a: 1 });
    await expect(api.getAuthConfig()).rejects.toMatchObject({ status: 409, message: 'No.', code: 'x' });
    expect(await api.logout()).toBeUndefined();
  });
});

describe('whether the server said no', () => {
  it('is yes for its own refusals, a 502 and 503 of its own included, and no for a proxy\'s page or no answer', () => {
    const own = { detail: 'Busy.' };
    expect([new ApiError(409, 'a', null, null, own), new ApiError(404, 'a'), new ApiError(500, 'a'), new ApiError(503, 'a', null, null, own)].map(wasRefused)).toEqual([true, true, true, true]);
    expect([new ApiError(502, 'a'), new ApiError(504, 'a'), new ApiError(522, 'a'), new TypeError('Network request failed')].map(wasRefused)).toEqual([false, false, false, false]);
  });
});
