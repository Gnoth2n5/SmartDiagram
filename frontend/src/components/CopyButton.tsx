import { useState } from 'react';
import { Check, Copy } from 'lucide-react';

interface CopyButtonProps {
  text: string;
  className: string;
  iconClassName: string;
}

export function CopyButton({ text, className, iconClassName }: CopyButtonProps) {
  const [copied, setCopied] = useState(false);

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
      setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard API may be unavailable in restricted contexts
    }
  };

  return (
    <button type="button" onClick={() => void handleCopy()} className={className}>
      {copied ? <Check className={`${iconClassName} text-emerald-400`} /> : <Copy className={iconClassName} />}
      {copied ? 'Copied' : 'Copy'}
    </button>
  );
}
