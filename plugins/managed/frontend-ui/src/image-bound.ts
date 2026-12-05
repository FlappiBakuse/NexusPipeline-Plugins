

const MEGABYTE = 1024 * 1024;
const imageTypes = new Set(['image/png', 'image/jpeg', 'image/webp', 'image/svg+xml']);

export async function boundedImage(blob: Blob, maxBytes: number): Promise<Blob> {
  const bitmap = await decodeBoundedImage(blob, maxBytes);
  bitmap.close();
  return blob;
}

export async function decodeBoundedImage(blob: Blob, maxBytes: number): Promise<ImageBitmap> {
  if (blob.size === 0 || blob.size > maxBytes || !imageTypes.has(blob.type))
    throw new Error('图片格式或大小不符合预览限制');
  if (blob.type === 'image/png') {
    const header = new Uint8Array(await blob.slice(0, 24).arrayBuffer());
    if (header.length < 24 || ![137, 80, 78, 71, 13, 10, 26, 10].every((byte, index) => header[index] === byte))
      throw new Error('PNG 图片无效');
    const dimensions = new DataView(header.buffer);
    const width = dimensions.getUint32(16); const height = dimensions.getUint32(20);
    if (!width || !height || width * height * 4 > 64 * MEGABYTE) throw new Error('图片像素超过预览限制');
  }
  const bitmap = await createImageBitmap(blob);
  if (!bitmap.width || !bitmap.height || bitmap.width * bitmap.height * 4 > 64 * MEGABYTE) {
    bitmap.close();
    throw new Error('图片像素超过预览限制');
  }
  return bitmap;
}

export async function loadedImages(element: HTMLElement, signal: AbortSignal): Promise<void> {
  signal.throwIfAborted();
  await Promise.all([...element.querySelectorAll<HTMLImageElement>('img[src]')].map(image => {
    if (image.complete) return;
    return new Promise<void>(resolve => {
      const done = () => {
        image.removeEventListener('load', done); image.removeEventListener('error', done);
        signal.removeEventListener('abort', done); resolve();
      };
      image.addEventListener('load', done, { once: true });
      image.addEventListener('error', done, { once: true });
      signal.addEventListener('abort', done, { once: true });
    });
  }));
  signal.throwIfAborted();
}

export function createImageQueue(signal: AbortSignal, maximum: number) {
  const jobs = new Map<Element, () => Promise<void>>();
  const queue: Element[] = [];
  let active = 0;
  let closed = false;
  const pump = () => {
    while (!closed && !signal.aborted && active < maximum && queue.length) {
      const element = queue.shift()!;
      const job = jobs.get(element);
      if (!job) continue;
      jobs.delete(element); active++;
      void job().catch(() => {}).finally(() => { active--; pump(); });
    }
  };
  const observer = new IntersectionObserver(entries => {
    for (const entry of entries) if (entry.isIntersecting && jobs.has(entry.target)) {
      observer.unobserve(entry.target); queue.push(entry.target);
    }
    pump();
  });
  const dispose = () => { closed = true; observer.disconnect(); jobs.clear(); queue.length = 0; };
  signal.addEventListener('abort', dispose, { once: true });
  return {
    observe(element: Element, load: () => Promise<void>, immediate: boolean) {
      if (closed || signal.aborted || jobs.has(element)) return;
      jobs.set(element, load);
      if (immediate) { queue.push(element); pump(); }
      else observer.observe(element);
    },
    unobserve(element: Element) { observer.unobserve(element); jobs.delete(element); },
    dispose,
  };
}
