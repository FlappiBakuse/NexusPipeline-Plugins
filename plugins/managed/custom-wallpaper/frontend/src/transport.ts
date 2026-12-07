import type { FrontendTransport } from '@nexuspipeline/extension-sdk';
import type { WallpaperPorts, WallpaperState } from './ports.js';
import { createIdentity, subscribeState } from '../../../frontend-ui/src/transport-invalidations.js';

export function wallpaperPorts(transport: FrontendTransport): WallpaperPorts {
  const readState = async (signal: AbortSignal): Promise<WallpaperState> =>
    await transport.invoke('read-state', {}, signal) as WallpaperState;
  const write = async (operation: string, input: unknown, signal: AbortSignal, id: string): Promise<WallpaperState> => {
    const value = await transport.invoke(operation, input, signal, id);
    try { signal.throwIfAborted(); return value as WallpaperState; }
    catch (error) { throw Object.assign(error instanceof Error ? error : new Error('wallpaper_save_outcome_unknown'), { uncertain: true }); }
  };
  return {
    connectionKind: async () => transport.connectionKind,
    readState,
    async readSettingsResult(operationId, signal) {
      const result = await transport.invoke('read-settings-result', { operationId }, signal) as { operationId: string; committed: boolean };
      return result.committed;
    },
    saveSettings: (patch, revision, signal, id) => write('save-settings', { patch, revision }, signal, id === undefined ? createIdentity() : id),
    async uploadAsset(file, signal) {
      signal.throwIfAborted();
      return await transport.upload('upload-asset', file, signal, createIdentity()) as WallpaperState;
    },
    savePalette: (id, palette, signal) => write('save-palette', { id, palette }, signal, createIdentity()),
    deleteAsset: (id, signal) => write('delete-asset', { id }, signal, createIdentity()),
    async readAsset(id, signal) {
      const image = await transport.image('read-asset', id, signal);
      if (signal.aborted) {
        image.release();
        signal.throwIfAborted();
      }
      signal.addEventListener('abort', () => image.release(), { once: true });
      return image.blob;
    },
    advanceRotation: readState,
    subscribe: (listener, readFailed) => subscribeState(refresh => transport.subscribe(refresh), readState, listener, readFailed)
  };
}
