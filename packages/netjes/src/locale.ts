import { usePagePayload } from './router.tsx';

/** The request culture the server rendered this page in (`AddNetjesLocalization`), e.g. `nl`; null without localization. */
export function useLocale(): string | null {
  return usePagePayload().locale ?? null;
}

/** The current page's alternate locale URLs as app-root-relative paths, including x-default when present. */
export function useAlternateLocales(): { locale: string; href: string }[] {
  return Object.entries(usePagePayload().localeAlternates ?? {}).map(([locale, href]) => ({ locale, href }));
}
