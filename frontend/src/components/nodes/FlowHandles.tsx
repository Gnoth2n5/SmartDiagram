import { Handle, Position } from '@xyflow/react';

const AUX_CLS = '!w-1.5 !h-1.5 !opacity-0 !pointer-events-none';

interface FlowHandlesProps {
  kind: 'source' | 'target';
  isHorizontal: boolean;
  active?: boolean;
  dotClass: string;
}

export function FlowHandles({ kind, isHorizontal, active = true, dotClass }: FlowHandlesProps) {
  if (kind === 'target') {
    return (
      <>
        <Handle id="top-tgt" type="target" position={Position.Top} className={active && !isHorizontal ? dotClass : AUX_CLS} />
        <Handle id="left-tgt" type="target" position={Position.Left} className={active && isHorizontal ? dotClass : AUX_CLS} />
        <Handle id="right-tgt" type="target" position={Position.Right} className={AUX_CLS} />
        <Handle id="bottom-tgt" type="target" position={Position.Bottom} className={AUX_CLS} />
      </>
    );
  }
  return (
    <>
      <Handle id="bottom-src" type="source" position={Position.Bottom} className={active && !isHorizontal ? dotClass : AUX_CLS} />
      <Handle id="right-src" type="source" position={Position.Right} className={active && isHorizontal ? dotClass : AUX_CLS} />
      <Handle id="left-src" type="source" position={Position.Left} className={AUX_CLS} />
      <Handle id="top-src" type="source" position={Position.Top} className={AUX_CLS} />
    </>
  );
}
