import { Platform } from 'react-native';
import { registerRootComponent } from 'expo';

import App from './App';

// registerRootComponent calls AppRegistry.registerComponent('main', () => App);
// It also ensures that whether you load the app in Expo Go or in a native build,
// the environment is set up appropriately. The web version (docs/SPEC.md 4.44) loads its fonts and names its page first: it is
// required only there, so that a release build for Android, where Platform.OS is a constant, leaves it and its fonts out.
registerRootComponent(Platform.OS === 'web' ? (require('./src/WebRoot') as typeof import('./src/WebRoot')).WebRoot : App);
