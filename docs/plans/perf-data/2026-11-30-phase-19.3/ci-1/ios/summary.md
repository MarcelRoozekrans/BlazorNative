# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 8e015ffd468e6cb7c022625ae7109e107d430765 |
| v015 | 10.0.404 | c34a5dfcd4fee18f34577cab35371c2173d5f03c |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 30 | 1166.078 | 963.751 | 1368.968 | 405.217 |
| head | dispatch | total | 35 | 8.772 | 7.644 | 10.471 | 2.826 |
| head | dispatch | lane | 35 | 4.173 | 0.631 | 5.848 | 5.217 |
| head | dispatch | dotnet | 35 | 4.434 | 2.667 | 7.552 | 4.885 |
| head | frame_apply | total | 35 | 3.369 | 1.720 | 6.416 | 4.696 |
| head | click_to_content | total | 35 | 12.470 | 10.352 | 19.258 | 8.906 |
| v015 | boot | total | 30 | 1077.668 | 957.842 | 1200.196 | 242.355 |
| v015 | dispatch | total | 35 | 0.252 | 0.151 | 2.750 | 2.599 |
| v015 | dispatch | lane | 35 | 0.227 | 0.123 | 0.434 | 0.312 |
| v015 | dispatch | dotnet | 35 | 0.034 | 0.018 | 0.070 | 0.052 |
| v015 | frame_apply | total | 35 | 2.072 | 1.414 | 4.107 | 2.694 |
| v015 | click_to_content | total | 35 | 2.874 | 2.013 | 11.046 | 9.033 |

## Per process

Each `<kind>-<run>.log` is one process. Run 0 is excluded. The click metrics have one median per process.

| side | kind | processes |
|---|---|---|
| head | boot | 30 |
| head | click | 7 |
| v015 | boot | 30 |
| v015 | click | 7 |

| side | metric | part | run | n | median |
|---|---|---|---|---|---|
| head | dispatch | total | 1 | 5 | 8.739 |
| head | dispatch | total | 2 | 5 | 8.902 |
| head | dispatch | total | 3 | 5 | 8.978 |
| head | dispatch | total | 4 | 5 | 8.608 |
| head | dispatch | total | 5 | 5 | 9.510 |
| head | dispatch | total | 6 | 5 | 7.949 |
| head | dispatch | total | 7 | 5 | 7.683 |
| head | dispatch | lane | 1 | 5 | 4.752 |
| head | dispatch | lane | 2 | 5 | 4.744 |
| head | dispatch | lane | 3 | 5 | 4.028 |
| head | dispatch | lane | 4 | 5 | 4.173 |
| head | dispatch | lane | 5 | 5 | 2.357 |
| head | dispatch | lane | 6 | 5 | 3.983 |
| head | dispatch | lane | 7 | 5 | 4.218 |
| head | dispatch | dotnet | 1 | 5 | 3.201 |
| head | dispatch | dotnet | 2 | 5 | 2.923 |
| head | dispatch | dotnet | 3 | 5 | 7.158 |
| head | dispatch | dotnet | 4 | 5 | 2.202 |
| head | dispatch | dotnet | 5 | 5 | 6.145 |
| head | dispatch | dotnet | 6 | 5 | 4.434 |
| head | dispatch | dotnet | 7 | 5 | 3.572 |
| head | frame_apply | total | 1 | 5 | 2.400 |
| head | frame_apply | total | 2 | 5 | 1.614 |
| head | frame_apply | total | 3 | 5 | 5.447 |
| head | frame_apply | total | 4 | 5 | 3.369 |
| head | frame_apply | total | 5 | 5 | 2.858 |
| head | frame_apply | total | 6 | 5 | 3.414 |
| head | frame_apply | total | 7 | 5 | 28.056 |
| head | click_to_content | total | 1 | 5 | 11.571 |
| head | click_to_content | total | 2 | 5 | 11.645 |
| head | click_to_content | total | 3 | 5 | 32.560 |
| head | click_to_content | total | 4 | 5 | 12.470 |
| head | click_to_content | total | 5 | 5 | 13.775 |
| head | click_to_content | total | 6 | 5 | 14.342 |
| head | click_to_content | total | 7 | 5 | 36.327 |
| v015 | dispatch | total | 1 | 5 | 0.275 |
| v015 | dispatch | total | 2 | 5 | 0.222 |
| v015 | dispatch | total | 3 | 5 | 0.243 |
| v015 | dispatch | total | 4 | 5 | 0.289 |
| v015 | dispatch | total | 5 | 5 | 0.241 |
| v015 | dispatch | total | 6 | 5 | 0.252 |
| v015 | dispatch | total | 7 | 5 | 0.124 |
| v015 | dispatch | lane | 1 | 5 | 0.236 |
| v015 | dispatch | lane | 2 | 5 | 0.162 |
| v015 | dispatch | lane | 3 | 5 | 0.224 |
| v015 | dispatch | lane | 4 | 5 | 0.261 |
| v015 | dispatch | lane | 5 | 5 | 0.187 |
| v015 | dispatch | lane | 6 | 5 | 0.227 |
| v015 | dispatch | lane | 7 | 5 | 0.107 |
| v015 | dispatch | dotnet | 1 | 5 | 0.041 |
| v015 | dispatch | dotnet | 2 | 5 | 0.034 |
| v015 | dispatch | dotnet | 3 | 5 | 0.057 |
| v015 | dispatch | dotnet | 4 | 5 | 0.033 |
| v015 | dispatch | dotnet | 5 | 5 | 0.052 |
| v015 | dispatch | dotnet | 6 | 5 | 0.026 |
| v015 | dispatch | dotnet | 7 | 5 | 0.022 |
| v015 | frame_apply | total | 1 | 5 | 1.872 |
| v015 | frame_apply | total | 2 | 5 | 4.028 |
| v015 | frame_apply | total | 3 | 5 | 3.640 |
| v015 | frame_apply | total | 4 | 5 | 3.789 |
| v015 | frame_apply | total | 5 | 5 | 2.072 |
| v015 | frame_apply | total | 6 | 5 | 1.366 |
| v015 | frame_apply | total | 7 | 5 | 1.317 |
| v015 | click_to_content | total | 1 | 5 | 2.507 |
| v015 | click_to_content | total | 2 | 5 | 11.201 |
| v015 | click_to_content | total | 3 | 5 | 4.383 |
| v015 | click_to_content | total | 4 | 5 | 4.388 |
| v015 | click_to_content | total | 5 | 5 | 2.874 |
| v015 | click_to_content | total | 6 | 5 | 5.094 |
| v015 | click_to_content | total | 7 | 5 | 1.808 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 35 | 0 of 30 |
| v015 | 0 of 35 | 0 of 30 |


A run fails above 5% dropped or with fewer than 30 samples (--min-runs).
