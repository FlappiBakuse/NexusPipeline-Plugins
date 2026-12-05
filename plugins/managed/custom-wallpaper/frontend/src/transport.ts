import type { FrontendTransport } from '@nexuspipeline/extension-sdk';
import type { WallpaperPorts, WallpaperState } from './ports.js';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';

export function wallpaperPorts(transport: FrontendTransport): WallpaperPorts {
  const readState = async (signal: AbortSignal): Promise<WallpaperState> =>
    decodeState(await transport.invoke('read-state', {}, signal));
  const write = async (operation: string, input: unknown, signal: AbortSignal, id: string): Promise<WallpaperState> => {
    const value = await transport.invoke(operation, input, signal, id);
    try { return decodeState(value); }
    catch (error) { throw Object.assign(error instanceof Error ? error : new Error('wallpaper_save_outcome_unknown'), { uncertain: true }); }
  };
  return {
    connectionKind: async () => transport.connectionKind,
    readState,
    async readSettingsResult(operationId, signal) {
      const result = await transport.invoke('read-settings-result', { operationId }, signal) as { operationId: string; committed: boolean };
      if (result.operationId !== operationId || typeof result.committed !== 'boolean') throw Error('wallpaper_result_unbound');
      return result.committed;
    },
    saveSettings: (patch, revision, signal, id) => write('save-settings', { patch, revision }, signal, id === undefined ? createIdentity() : id),
    async uploadAsset(file, signal) {
      signal.throwIfAborted();
      return decodeState(await transport.upload('upload-asset', file, signal, createIdentity()));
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
    subscribe(listener, readFailed) {
      const request = new AbortController();
      let pending: Promise<void> | undefined;
      let changed = false, stale = false;
      const publish = () => {
        changed = true;
        if (pending || request.signal.aborted) return;
        pending = (async () => {
          do {
            changed = false;
            try {
              const next = await readState(request.signal);
              if (request.signal.aborted) return;
              listener(next);
              stale = false;
            } catch {
              if (!request.signal.aborted && !stale) {
                stale = true;
                try { readFailed(); }
                catch { console.warn('wallpaper_state_failure_listener_failed'); }
              }
            }
          } while (changed && !request.signal.aborted);
        })().finally(() => {
          pending = undefined;
          if (changed && !request.signal.aborted) publish();
        });
      };
      const unsubscribe = transport.subscribe(publish);
      return () => { request.abort(); unsubscribe(); };
    }
  };
}

function decodeState(input: unknown): WallpaperState {
  const value = input as WallpaperState;
  if (!value || !Number.isSafeInteger(value.revision) || value.revision < 0 || typeof value.enabled !== 'boolean' ||
      typeof value.effectiveEnabled !== 'boolean' || !Array.isArray(value.assets) || value.assets.length > 32 ||
      !Array.isArray(value.order) || !value.effects || !value.rotation)
    throw new Error('wallpaper_state_invalid');
  const ids = new Set<string>();
  for (const asset of value.assets) {
    if (!/^[0-9a-f]{64}$/.test(asset.id) || ids.has(asset.id) || typeof asset.name !== 'string' ||
        !Number.isSafeInteger(asset.sizeBytes) || asset.sizeBytes < 1 || asset.sizeBytes > 8388608)
      throw new Error('wallpaper_asset_invalid');
    ids.add(asset.id);
  }
  if (value.order.length !== ids.size || new Set(value.order).size !== ids.size ||
      value.order.some(id => !ids.has(id)) || value.currentId !== undefined && !ids.has(value.currentId))
    throw new Error('wallpaper_order_invalid');
  return value;
}
