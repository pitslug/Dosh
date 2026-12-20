import { Linking, StyleSheet, View } from 'react-native';
import type { Update } from '../update';
import { releasePage } from '../versions';
import { Button, T } from './parts';
import { C } from './theme';

/** A new version of the app, and the button that fetches and installs it (docs/SPEC.md 4.41). */
export function UpdateBox({ update }: { update: Update }) {
  const { stage, version } = update;
  return (
    <View style={s.box}>
      <T face="bold" accessibilityLiveRegion="polite">
        {stage.at === 'loading' ? `Downloading ${version}` : stage.at === 'failed' ? stage.words : `New version: ${version}`}
      </T>
      {stage.at === 'loading' && (
        <View style={s.line}>
          <View style={s.track} accessible accessibilityRole="progressbar" accessibilityLabel="Download" accessibilityValue={stage.percent === null ? {} : { min: 0, max: 100, now: stage.percent }}><View style={[s.done, { width: `${stage.percent ?? 0}%` }]} /></View>
          <T color={C.muted} style={s.percent}>{stage.percent === null ? '' : `${stage.percent}%`}</T>
        </View>
      )}
      {stage.at === 'offered' && <Button label="Update" onPress={update.start} />}
      {stage.at === 'loading' && <Button ghost label="Cancel" onPress={update.cancel} />}
      {stage.at === 'ready' && <><Button label="Install" onPress={update.install} /><Button ghost label="Download again" onPress={update.start} /></>}
      {stage.at === 'failed' && <><Button label="Try again" onPress={update.start} /><Button ghost label="Open GitHub" onPress={() => void Linking.openURL(releasePage(version))} /></>}
    </View>
  );
}

const s = StyleSheet.create({
  box: { gap: 10, padding: 14, borderRadius: 14, backgroundColor: C.nowBg },
  line: { flexDirection: 'row', alignItems: 'center', gap: 10 },
  track: { flex: 1, height: 8, borderRadius: 4, overflow: 'hidden', backgroundColor: C.surface },
  done: { height: 8, borderRadius: 4, backgroundColor: C.now },
  percent: { width: 48, textAlign: 'right' },
});
