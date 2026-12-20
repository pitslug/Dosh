import { readServerAddress } from './server';

const url = (text: string, allowHttp = false) => { const r = readServerAddress(text, allowHttp); return r.ok ? r.url : null; };

describe('the server address a person types', () => {
  it('is HTTPS when they give no scheme, with slashes at the end and capitals in the name put right', () => {
    expect(url('dosh.example.net')).toBe('https://dosh.example.net');
    expect(url('  HTTPS://Dosh.Example.net//  ')).toBe('https://dosh.example.net');
    expect(url('dosh.example.net:8443')).toBe('https://dosh.example.net:8443');
  });
  it('keeps the folder a proxy serves it under', () => {
    expect(url('example.net/Money/')).toBe('https://example.net/Money');
  });
  it('is refused over plain HTTP, except in a development build', () => {
    expect(readServerAddress('http://192.168.1.4:5080', false)).toEqual({ ok: false, why: 'The app only connects over HTTPS.' });
    expect(url('http://localhost:5085', true)).toBe('http://localhost:5085');
  });
  it('is refused when it is not an address, or hides another host', () => {
    for (const bad of ['', ' ', 'two words', 'ftp://a.example', 'https://a.example@evil.example', 'a.example?x=1', 'a.example#x', 'https:///a', 'a.example/../b c', '-a.example']) expect(url(bad)).toBeNull();
    expect(readServerAddress('a.example:99999', false)).toEqual({ ok: false, why: 'Check the number after the colon.' });
  });
});
