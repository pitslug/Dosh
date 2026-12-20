import { APP_VERSION, judge, older } from './versions';

describe('the app and its server', () => {
  it('stops an app older than the oldest the server works with', () => {
    expect(judge({ version: '1.4.0', oldestApp: '1.3.0' }, '1.2.9', '1.2.0')).toBe('updateApp');
    expect(judge({ version: '1.4.0', oldestApp: '1.3.0' }, '1.3.0', '1.2.0')).toBe('ok');
  });
  it('stops at a server older than the app needs', () => {
    expect(judge({ version: '1.1.0' }, '1.2.0', '1.2.0')).toBe('updateServer');
    expect(judge({ version: '1.2.0', oldestApp: '1.2.0' }, '1.2.0', '1.2.0')).toBe('ok');
  });
  it('compares numbers, not letters', () => {
    expect(older('1.9.0', '1.10.0')).toBe(true);
    expect(older('1.10.0', '1.9.9')).toBe(false);
    expect(older('2.0.0', '1.99.99')).toBe(false);
    expect(older('1.2.0', '1.2.0')).toBe(false);
  });
  it('lets a development or a test build through, and an answer that makes no sense', () => {
    for (const v of ['0.0.0', '0.0.0-dev', '1.1.1-dev.4+abc1234', '1.1.1-test.7', undefined, null, 3, '', '1.1']) {
      expect(judge({ version: v }, '1.2.0', '1.2.0')).toBe('ok');
      expect(judge({ version: '9.0.0', oldestApp: v }, '1.2.0', '1.2.0')).toBe('ok');
      expect(older(v, '9.9.9')).toBe(false);
    }
  });
  it('is a development build in the repository', () => expect(APP_VERSION).toBe('0.0.0'));
});
