import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { Image, ImageConfigProvider } from '../src/image.tsx';
import { parseInitialPayload } from '../src/payload.ts';

describe('Image aspect', () => {
  it('uses a CSS cut when the processor cannot cut', () => {
    const config = { path: '/_netjes/image', widths: [640], aspects: ['16:9'], cuts: false };
    const options = { aspect: '16/9', focus: { x: 0.75, y: 0.25 } };
    render(
      <ImageConfigProvider value={config}>
        <Image src="/media/picture.png" width={320} alt="Coast" {...options} />
      </ImageConfigProvider>,
    );

    const image = screen.getByRole('img', { name: 'Coast' });
    expect(image.getAttribute('height')).toBe('180');
    expect(image.style.objectFit).toBe('cover');
    expect(image.style.aspectRatio.replaceAll(' ', '')).toBe('16/9');
    expect(image.style.objectPosition).toBe('75% 25%');
    expect(image.getAttribute('srcset')).not.toContain('ar=');
  });

  it('uses the advertised aspect in both URLs when the server cuts', () => {
    const images = { path: '/_netjes/image', widths: [320, 640], aspects: ['16:9'], cuts: true };
    const { document } = parseInitialPayload({
      kind: 'page', route: '/', page: 'app/page.tsx', url: '/', version: 'test',
      segments: [], params: {}, props: {}, shared: null, status: 200,
      document: { lang: 'en', assets: { scripts: [], stylesheets: [], modulePreloads: [] }, images },
    });
    if (!document.images) throw new Error('Missing image configuration');
    const options = { aspect: '16/9' };
    render(
      <ImageConfigProvider value={document.images}>
        <Image src="/media/picture.png" width={320} alt="Coast" {...options} />
      </ImageConfigProvider>,
    );

    const image = screen.getByRole('img', { name: 'Coast' });
    expect(new URL(image.getAttribute('src') ?? '', location.href).searchParams.get('ar')).toBe('16:9');
    expect(image.getAttribute('srcset')?.match(/ar=16%3A9/g)).toHaveLength(2);
    // Keep the frame even when the response bytes are from a format the processor leaves uncut.
    expect(image.style.objectFit).toBe('cover');
  });

  it('cuts unlisted and unoptimized images with CSS even when the server can cut', () => {
    const config = { path: '/_netjes/image', widths: [640], aspects: ['16:9'], cuts: true };
    const options = { aspect: '4/3' };
    render(
      <ImageConfigProvider value={config}>
        <Image src="/media/picture.png" width={320} height={320} alt="Coast" {...options} />
        <Image src="/media/other.png" width={320} height={180} alt="Original" {...{ aspect: '16/9' }} unoptimized />
      </ImageConfigProvider>,
    );

    const image = screen.getByRole('img', { name: 'Coast' });
    expect(image.style.objectFit).toBe('cover');
    expect(image.style.height).toBe('auto');
    expect(image.style.aspectRatio.replaceAll(' ', '')).toBe('4/3');
    expect(image.getAttribute('srcset')).not.toContain('ar=');
    const original = screen.getByRole('img', { name: 'Original' });
    expect(original.style.objectFit).toBe('cover');
    expect(original.getAttribute('src')).toBe('/media/other.png');
  });
});
