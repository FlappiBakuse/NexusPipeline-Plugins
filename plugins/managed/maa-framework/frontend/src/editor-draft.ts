import type { EditorDraftScope } from '@nexuspipeline/extension-sdk';
import type { MaaEditorState, MaaProfile, MaaSchema } from './ports.js';
import { MaaSources } from './maa-sources.js';
import { MaaSecretDrafts } from './secret-drafts.js';
import { ordinaryProfile } from './ordinary-profile.js';

type OrdinaryEditor = { profile: ReturnType<typeof ordinaryProfile>; source: string; confirmed: boolean; preset: string; advanced: boolean };

interface EditorDraft {
  editor?: MaaEditorState;
  profile?: MaaProfile;
  schema?: MaaSchema;
  sources: MaaSources;
  preset: string;
  preview?: unknown;
  previewProfile: string;
  version: number;
  advanced: boolean;
  restored?: OrdinaryEditor;
}

export function editorDraft(scope: EditorDraftScope) {
  const state = scope.retain<EditorDraft>('editor', () => {
    const tray = scope.retain<{ restored?: OrdinaryEditor; capture?: () => OrdinaryEditor | undefined }>('tray:ordinary', () => ({}));
    const state: EditorDraft = { sources: new MaaSources(), preset: '', previewProfile: '', version: 0, advanced: false,
      restored: tray.restored };
    delete tray.restored;
    tray.capture = () => state.restored ?? (state.profile && (state.version || state.advanced) ? {
      profile: ordinaryProfile(state.profile, state.schema), source: state.sources.id, confirmed: state.sources.confirmed,
      preset: state.preset, advanced: state.advanced
    } : undefined);
    return state;
  });
  const secrets = scope.protect('secrets', () => new MaaSecretDrafts(), value => value.clear());
  return { state, secrets };
}
