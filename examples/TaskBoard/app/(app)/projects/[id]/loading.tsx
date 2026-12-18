/** Reserve the header until the project layout arrives. The filters wrap just as on the board. */
export default function ProjectLoading() {
  return (
    <div aria-busy="true" aria-label="Loading" className="grid gap-5 px-8 py-6 motion-safe:animate-pulse [[data-project]_&]:p-0">
      <div className="mb-1 grid gap-4 border-b border-ink-800 pb-4 [[data-project]_&]:hidden">
        <div className="flex flex-wrap items-end justify-between gap-4">
          <div className="w-40 rounded bg-ink-900">
            <div className="key">&nbsp;</div>
            <div className="h-8" />
          </div>
          <div className="grid w-72 gap-0.5 rounded bg-ink-900 text-sm">
            <div className="text-[12px]">&nbsp;</div>
            <div className="h-7" />
          </div>
        </div>
        <div className="h-8 w-40 rounded bg-ink-900" />
      </div>
      <div aria-hidden="true" className="flex flex-wrap items-end gap-3">
        {['w-64', 'w-36'].map(width => (
          <div key={width} className={`grid gap-1 ${width}`}>
            <div className="label w-16 rounded bg-ink-900">&nbsp;</div>
            {width === 'w-64' ? <input disabled className="field py-1.5" /> : <select disabled className="field py-1.5" />}
          </div>
        ))}
        <div className="mb-2 h-5 w-32 rounded bg-ink-900" />
        <div className="h-8 w-16 rounded bg-ink-900" />
      </div>
      <div className="grid gap-4 lg:grid-cols-4">
        {[0, 1, 2, 3].map((column) => (
          <div key={column} className="grid content-start gap-3 rounded-card bg-ink-900/60 p-3">
            <div className="h-4 w-24 rounded bg-ink-800" />
            <div className="h-20 rounded-lg bg-ink-850" />
            <div className="h-20 rounded-lg bg-ink-850" />
          </div>
        ))}
      </div>
    </div>
  );
}
