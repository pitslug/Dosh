import { afterEach, describe, expect, it } from 'vitest';
import { FOLDS_KEY, loadFolds, readFolds, saveFolds } from './simFolds';

afterEach(() => localStorage.clear());

describe('the simulator folds, kept per browser under sim-folds', () => {
  it('is one key', () => expect(FOLDS_KEY).toBe('sim-folds'));

  it('nothing stored folds nothing', () => {
    expect(readFolds(null)).toEqual({ details: false, strategy: false, recycling: false });
  });

  it('reads each fold that is a boolean', () => {
    expect(readFolds('{"details":true,"strategy":false,"recycling":true}')).toEqual({ details: true, strategy: false, recycling: true });
  });

  it('ignores anything else: text that is not JSON, a value that is not an object, a fold that is not a boolean', () => {
    const none = { details: false, strategy: false, recycling: false };
    expect(readFolds('not json')).toEqual(none);
    expect(readFolds('true')).toEqual(none);
    expect(readFolds('[true,true,true]')).toEqual(none);
    expect(readFolds('null')).toEqual(none);
    expect(readFolds('{"details":"yes","strategy":1,"recycling":null}')).toEqual(none);
    expect(readFolds('{"details":true,"strategy":"true"}')).toEqual({ details: true, strategy: false, recycling: false });
  });

  it('keeps no key it does not know', () => {
    expect(Object.keys(readFolds('{"details":true,"other":true}'))).toEqual(['details', 'strategy', 'recycling']);
  });

  it('saves and loads', () => {
    saveFolds({ details: true, strategy: false, recycling: true });
    expect(JSON.parse(localStorage.getItem('sim-folds') ?? '')).toEqual({ details: true, strategy: false, recycling: true });
    expect(loadFolds()).toEqual({ details: true, strategy: false, recycling: true });
  });
});
