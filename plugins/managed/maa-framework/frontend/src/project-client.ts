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

type Node = { kind: 'inline'; value: unknown } | {
  kind: 'object' | 'array' | 'string';
  pages: readonly { sha256: string }[];
};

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
    const page = async <T>(asset: string): Promise<T> => {
      const value = await this.request<{ contentBase64: string }>('page', { previewId: preview.previewId, asset }, signal);
      const bytes = Uint8Array.from(atob(value.contentBase64), character => character.charCodeAt(0));
      return JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes)) as T;
    };
    const expand = async (node: Node): Promise<unknown> => {
      if (node.kind === 'inline') return node.value;
      const members: unknown[] = [];
      for (const reference of node.pages) {
        members.push(...await page<unknown[]>('editor-page-' + reference.sha256));
      }
      if (node.kind === 'string') return members.join('');
      const values: unknown[] = [];
      if (node.kind === 'array') {
        for (const member of members as Node[]) values.push(await expand(member));
        return values;
      }
      const object: Record<string, unknown> = Object.create(null);
      for (const pair of members as { name: string; node: Node }[]) object[pair.name] = await expand(pair.node);
      return object;
    };
    const root = await page<Record<string, unknown>>(preview.rootIndex);
    if (root.format !== 'maa.editor.index' || root.version !== 1) throw new Error('maa_editor_format_unknown');
    const profile = { ...root.profile as Record<string, unknown> };
    for (const key of ['schema', 'translations', 'configurationBindings', 'diagnostics']) root[key] = await expand(root[key] as Node);
    for (const key of ['Tasks', 'Pretasks', 'GlobalOptions', 'ResourceOptions', 'ControllerOptions']) profile[key] = await expand(profile[key] as Node);
    return { ...root, profile };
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
