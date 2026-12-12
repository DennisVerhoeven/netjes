export type MetadataImageProps<TProps = Record<string, never>> = {
  params: Record<string, string | undefined>;
  props: TProps;
};
