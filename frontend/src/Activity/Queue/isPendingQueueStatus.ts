// A pending release's queue status is its PendingReleaseReason; the queue leaves fallback releases out
function isPendingQueueStatus(status: string) {
  return status === 'delay' || status === 'downloadClientUnavailable';
}

export default isPendingQueueStatus;
