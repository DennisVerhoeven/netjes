import { pages } from 'virtual:netjes/pages';
import { renderMetadataImage as generated } from 'virtual:netjes/metadata-images';
import { createServerRenderer } from './server-render.tsx';
import type { metadataImages } from './sidecar/metadata-images.ts';

export const { render, renderToStream } = createServerRenderer(pages);

// Typed from a real module, so the published declarations never import the build's virtual module, which an app that
// type-checks its dependencies cannot resolve.
export const renderMetadataImage: ReturnType<typeof metadataImages> | undefined = generated;
