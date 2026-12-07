import type { FrontendTransport, SurfaceContext } from '@nexuspipeline/extension-sdk';
import { createIdentity } from '../../../frontend-ui/src/transport-invalidations.js';
import type { MaaProtectedEdit, MaaSecretState } from './secret-drafts.js';

interface ProjectContext {
  scriptName: string;
  scriptRevision: number;
  bindingRevision: number;
  selectionRevision: number;
  selection: Record<string, unknown> | null;
  sourcePreviewAllowed: boolean;
  isDraft: boolean;
  protectedInputs?: MaaSecretState[];
}

interface Discovery {
  Interfaces: string[];
  Sources: { Id: string; Name: string; Kind: string; Path: string; InstanceId: string }[];
}

interface Preview {
  previewId: string;
  rootIndex: string;
}

export class MaaProjectClient {
  private state: ProjectContext | undefined;
  private previewId = '';

  constructor(private readonly transport: FrontendTransport, private readonly context: SurfaceContext) {}

  private get script(): boolean { return this.context.surfaceId === 'automation.script.editor'; }

  private get revisionInput(): Record<string, number> {
    return this.script ? { expectedScriptRevision: this.state!.scriptRevision }
      : { expectedBindingRevision: this.state!.bindingRevision };
  }

  get isDraft(): boolean { return this.state?.isDraft === true; }
  get selectionVersion(): string { return String(this.state?.selectionRevision ?? 0); }
  get protectedStates(): readonly MaaSecretState[] { return this.state?.protectedInputs ?? []; }

  async read(signal: AbortSignal): Promise<{ name: string; selection: Record<string, unknown> | null }> {
    const state = await this.request<ProjectContext>('context', {}, signal);
    this.state = state;
    return { name: state.scriptName, selection: state.selection };
  }

  discover(selection: Record<string, unknown>, signal: AbortSignal): Promise<Discovery> {
    return this.request('discover', { ...this.revisionInput, selection }, signal);
  }

  async select(selection: Record<string, unknown>, signal: AbortSignal, protectedInputs: readonly MaaProtectedEdit[]): Promise<void> {
    if (this.script && protectedInputs.length) throw new Error('脚本项目的受保护字段请在账号绑定中配置。');
    const input = { ...this.revisionInput, expectedSelectionRevision: this.state!.selectionRevision,
      providerId: 'maa-framework', selection, ...(protectedInputs.length ? { protectedInputs } : {}) };
    const saved = await this.request<{ revision: number }>('select', input, signal, createIdentity());
    this.state!.selectionRevision = saved.revision;
    const states = new Map(this.protectedStates.map(state => [state.key, state]));
    for (const edit of protectedInputs) {
      if (edit.intent === 'keep') continue;
      states.set(edit.key, { key: edit.key, revision: edit.expectedRevision + 1,
        isConfigured: edit.intent === 'set', isReadable: edit.intent === 'set' });
    }
    this.state!.protectedInputs = [...states.values()];
  }

  async editor(signal: AbortSignal, selection?: Record<string, unknown>): Promise<Record<string, unknown>> {
    await this.close();
    const choice = selection && { ...selection };
    if (choice) {
      delete choice.SourcePreview;
      if (!this.script && this.state!.selectionRevision === 0 && this.state!.sourcePreviewAllowed) choice.SourcePreview = true;
    }
    const preview = await this.request<Preview>('preview', { ...this.revisionInput, selection: choice }, signal);
    this.previewId = preview.previewId;
    const bytes = (base64: string) => Uint8Array.from(atob(base64), character => character.charCodeAt(0));
    const readAsset = async (asset: string) => {
      const value = await this.request<{ contentBase64: string }>('page', { previewId: preview.previewId, asset }, signal);
      return bytes(value.contentBase64);
    };
    const decoder = new TextDecoder('utf-8', { fatal: true });
    const root = JSON.parse(decoder.decode(await readAsset(preview.rootIndex))) as Record<string, unknown>;
    if (!root.pages) return root;
    const fragments: string[] = [];
    for (const asset of root.pages as string[]) {
      const encoded = JSON.parse(new TextDecoder().decode(await readAsset(asset))) as string;
      fragments.push(decoder.decode(bytes(encoded), { stream: true }));
    }
    fragments.push(decoder.decode());
    return JSON.parse(fragments.join('')) as Record<string, unknown>;
  }

  async close(): Promise<void> {
    const previewId = this.previewId;
    this.previewId = '';
    if (previewId) await this.request('release', { previewId }, AbortSignal.timeout(3000)).catch(() => {});
  }

  private async request<T>(operation: Parameters<FrontendTransport['project']>[1], input: Record<string, unknown>, signal: AbortSignal, operationId?: string): Promise<T> {
    try {
      const value = await this.transport.project(this.context, operation, input, signal, operationId);
      signal.throwIfAborted();
      return value as T;
    } catch (error) {
      if (error instanceof Error && ['project_maa_input_invalid', 'request_invalid'].includes(error.message))
        throw new Error('无法读取项目，请检查所选接口、来源配置和运行文件后重试。', { cause: error });
      if (error instanceof Error && error.message === 'project_maa_saved_configuration_required')
        throw new Error('请先为此绑定保存所选来源的配置快照。', { cause: error });
      throw error;
    }
  }
}
