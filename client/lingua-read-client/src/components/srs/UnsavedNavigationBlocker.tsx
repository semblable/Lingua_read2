import { useContext, useEffect } from 'react';
import { UNSAFE_DataRouterContext, useBlocker, type Blocker } from 'react-router-dom';

type BlockerProps = {
  dirtyRef: React.MutableRefObject<boolean>;
  onBlocked: (blocker: Blocker) => void;
  onUnblocked: () => void;
};

function InnerDataRouterBlocker({ dirtyRef, onBlocked, onUnblocked }: BlockerProps) {
  const blocker = useBlocker(({ currentLocation, nextLocation }) => {
    if (!dirtyRef.current) return false;
    return currentLocation.pathname !== nextLocation.pathname ||
      currentLocation.search !== nextLocation.search;
  });

  useEffect(() => {
    if (blocker.state === 'blocked') {
      onBlocked(blocker);
    } else if (blocker.state === 'unblocked') {
      onUnblocked();
    }
  }, [blocker, onBlocked, onUnblocked]);

  return null;
}

export default function UnsavedNavigationBlocker(props: BlockerProps) {
  const dataRouterContext = useContext(UNSAFE_DataRouterContext);
  if (!dataRouterContext) return null;
  return <InnerDataRouterBlocker {...props} />;
}
