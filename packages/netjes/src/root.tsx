import type { ReactNode } from 'react';
import { QueryShell } from 'virtual:netjes/query';
import { Document } from './document.tsx';
import { ImageConfigProvider } from './image.tsx';
import { HeadContext } from './metadata.tsx';
import { documentLang } from './lang.ts';
import { NonceProvider } from './nonce.tsx';
import { PublicConfigProvider } from './public-config.tsx';
import type { ModuleLoader, RouteModules } from './modules.ts';
import type { DocumentInfo, InitialPayload } from './payload.ts';
import { RouterProvider } from './router.tsx';
import { VitalsEndpointProvider } from './vitals-config.ts';

type RootProps = { payload: InitialPayload; modules: RouteModules; loader: ModuleLoader; dataJson: string };

/** App-wide configuration the server sends with the first document (it does not change between navigations). */
function RootProviders({ info, children }: { info: DocumentInfo; children: ReactNode }) {
  let element = children;
  if (info.images) element = <ImageConfigProvider value={info.images}>{element}</ImageConfigProvider>;
  if (info.publicConfig) element = <PublicConfigProvider value={info.publicConfig}>{element}</PublicConfigProvider>;
  if (info.nonce) element = <NonceProvider value={info.nonce}>{element}</NonceProvider>;
  if (info.vitalsEndpoint) element = <VitalsEndpointProvider value={info.vitalsEndpoint}>{element}</VitalsEndpointProvider>;
  return element;
}

/** The same tree on the server and in the browser, so hydration matches. */
export function Root({ payload, modules, loader, dataJson }: RootProps) {
  const info = payload.document;
  const head = {
    siteUrl: info.siteUrl,
    basePath: payload.basePath ?? '',
    manifestFile: Boolean(info.head?.manifest),
    iconFiles: (info.head?.icons.length ?? 0) > 0,
  };
  return (
    <Document info={info} lang={documentLang(payload, info.lang)} dataJson={dataJson}>
      <HeadContext value={head}>
        <RootProviders info={payload.document}>
          <RouterProvider
            initial={payload}
            instantLoading={payload.document.instantLoading !== false}
            initialModules={modules}
            loader={loader}
            errorPage={payload.document.errorPage}
            documentLang={payload.document.lang}
            shell={QueryShell}
          />
        </RootProviders>
      </HeadContext>
    </Document>
  );
}
