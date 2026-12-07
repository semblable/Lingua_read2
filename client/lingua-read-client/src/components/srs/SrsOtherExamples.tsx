type Phrase = { srsPhraseId?: number; sentence?: string | null };

export default function SrsOtherExamples({ phrases }: { phrases: readonly Phrase[] }) {
  const examples = phrases.filter(phrase => phrase.sentence?.trim());
  if (examples.length === 0) return null;

  return (
    <details className="mt-2 text-start">
      <summary className="small">Other examples ({examples.length})</summary>
      <ul className="mb-0 mt-1 ps-4">
        {examples.map((phrase, idx) => (
          <li
            key={(phrase.srsPhraseId != null && phrase.srsPhraseId > 0) ? phrase.srsPhraseId : `${phrase.sentence ?? ''}-${idx}`}
            className="srs-other-phrases mb-1 text-break"
            dir="auto"
          >
            {phrase.sentence}
          </li>
        ))}
      </ul>
    </details>
  );
}
