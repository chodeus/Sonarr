// A pending release, delayed or waiting for its download client, is the only kind of queue item a grab takes
function isPendingQueueStatus(status: string) {
  return status === 'delay' || status === 'downloadClientUnavailable';
}

export default isPendingQueueStatus;
