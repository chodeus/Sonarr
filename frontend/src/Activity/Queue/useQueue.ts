import {
  keepPreviousData,
  useMutationState,
  useQueryClient,
} from '@tanstack/react-query';
import { useCallback, useMemo, useState } from 'react';
import { Filter, FilterBuilderProp } from 'Filters/Filter';
import { useCustomFiltersList } from 'Filters/useCustomFilters';
import useApiMutation from 'Helpers/Hooks/useApiMutation';
import usePage from 'Helpers/Hooks/usePage';
import usePagedApiQuery from 'Helpers/Hooks/usePagedApiQuery';
import { filterBuilderValueTypes } from 'Helpers/Props';
import Queue from 'typings/Queue';
import { ApiError } from 'Utilities/Fetch/fetchJson';
import getQueryString from 'Utilities/Fetch/getQueryString';
import findSelectedFilters from 'Utilities/Filter/findSelectedFilters';
import getErrorMessage from 'Utilities/Object/getErrorMessage';
import translate from 'Utilities/String/translate';
import { useQueueOptions } from './queueOptionsStore';

interface BulkQueueData {
  ids: number[];
}

const QUEUE_ACTION = 'queueAction';

export const FILTERS: Filter[] = [
  {
    key: 'all',
    label: () => translate('All'),
    filters: [],
  },
  {
    key: 'excludeUnknownSeriesItems',
    label: () => translate('ExcludeUnknownSeriesItems'),
    filters: [
      {
        key: 'includeUnknownSeriesItems',
        value: [false],
        type: 'equal',
      },
    ],
  },
];

export const FILTER_BUILDER: FilterBuilderProp<Queue>[] = [
  {
    name: 'seriesIds',
    label: () => translate('Series'),
    type: 'equal',
    valueType: filterBuilderValueTypes.SERIES,
  },
  {
    name: 'quality',
    label: () => translate('Quality'),
    type: 'equal',
    valueType: filterBuilderValueTypes.QUALITY,
  },
  {
    name: 'languages',
    label: () => translate('Languages'),
    type: 'contains',
    valueType: filterBuilderValueTypes.LANGUAGE,
  },
  {
    name: 'protocol',
    label: () => translate('Protocol'),
    type: 'equal',
    valueType: filterBuilderValueTypes.PROTOCOL,
  },
  {
    name: 'status',
    label: () => translate('Status'),
    type: 'equal',
    valueType: filterBuilderValueTypes.QUEUE_STATUS,
  },
  {
    name: 'includeUnknownSeriesItems',
    label: () => translate('UnknownSeriesItems'),
    type: 'equal',
    valueType: filterBuilderValueTypes.BOOL,
  },
];

const useQueue = () => {
  const { page, goToPage } = usePage('queue');
  const { pageSize, selectedFilterKey, sortKey, sortDirection } =
    useQueueOptions();
  const customFilters = useCustomFiltersList('queue');

  const filters = useMemo(() => {
    return findSelectedFilters(selectedFilterKey, FILTERS, customFilters);
  }, [selectedFilterKey, customFilters]);

  const { refetch, ...query } = usePagedApiQuery<Queue>({
    path: '/queue',
    page,
    pageSize,
    filters,
    sortKey,
    sortDirection,
    queryOptions: {
      placeholderData: keepPreviousData,
    },
  });

  return {
    ...query,
    goToPage,
    page,
    refetch,
  };
};

export default useQueue;

export const useFilters = () => {
  return FILTERS;
};

const useRemovalOptions = () => {
  const { removalOptions } = useQueueOptions();

  return {
    removalMethod: removalOptions.removalMethod,
    blocklistMethod: removalOptions.blocklistMethod,
  };
};

// A row's own action names its item in the mutation key, a bulk action in its variables
export const useBusyQueueItemIds = () => {
  const ids = useMutationState({
    filters: { mutationKey: [QUEUE_ACTION], status: 'pending' },
    select: ({ options, state }) => {
      const id = options.mutationKey?.[1] as number | undefined;

      return id === undefined ? (state.variables as BulkQueueData).ids : [id];
    },
  });

  return useMemo(() => ids.flat(), [ids]);
};

// A failed action keeps its message until it runs again or is cleared, a row's only while the row is on the page; the queue
// reloads either way, as a bulk action that fails for some items still acts on the others
const useQueueAction = (fallbackError: string, id?: number) => {
  const queryClient = useQueryClient();
  const [error, setError] = useState<string | null>(null);

  const clearError = useCallback(() => {
    setError(null);
  }, []);

  return {
    error,
    clearError,
    mutationOptions: {
      mutationKey: id === undefined ? [QUEUE_ACTION] : [QUEUE_ACTION, id],
      onMutate: clearError,
      onError: (apiError: ApiError) => {
        setError(getErrorMessage(apiError, fallbackError));
      },
      onSettled: () => {
        queryClient.invalidateQueries({ queryKey: ['/queue'] });
      },
    },
  };
};

export const useRemoveQueueItem = (id: number) => {
  const removalOptions = useRemovalOptions();
  const { error, mutationOptions } = useQueueAction(
    translate('RemoveFromQueueError'),
    id
  );

  const { mutate, isPending } = useApiMutation<unknown, void>({
    path: `/queue/${id}${getQueryString(removalOptions)}`,
    method: 'DELETE',
    mutationOptions,
  });

  return {
    removeQueueItem: mutate,
    isRemoving: isPending,
    removeError: error,
  };
};

export const useRemoveQueueItems = () => {
  const removalOptions = useRemovalOptions();
  const { error, clearError, mutationOptions } = useQueueAction(
    translate('RemoveFromQueueError')
  );

  const { mutate, isPending } = useApiMutation<unknown, BulkQueueData>({
    path: `/queue/bulk${getQueryString(removalOptions)}`,
    method: 'DELETE',
    mutationOptions,
  });

  return {
    removeQueueItems: mutate,
    isRemoving: isPending,
    removeError: error,
    clearRemoveError: clearError,
  };
};

export const useGrabQueueItem = (id: number) => {
  const { error, mutationOptions } = useQueueAction(
    translate('InteractiveSearchGrabError'),
    id
  );

  const { mutate, isPending } = useApiMutation<unknown, void>({
    path: `/queue/grab/${id}`,
    method: 'POST',
    mutationOptions,
  });

  return {
    grabQueueItem: mutate,
    isGrabbing: isPending,
    grabError: error,
  };
};

export const useGrabQueueItems = () => {
  const { error, clearError, mutationOptions } = useQueueAction(
    translate('InteractiveSearchGrabError')
  );

  // Explicitly define the types for the mutation so we can pass in no arguments to mutate as expected.
  const { mutate, isPending } = useApiMutation<unknown, BulkQueueData>({
    path: '/queue/grab/bulk',
    method: 'POST',
    mutationOptions,
  });

  return {
    grabQueueItems: mutate,
    isGrabbing: isPending,
    grabError: error,
    clearGrabError: clearError,
  };
};
