# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 8e015ffd468e6cb7c022625ae7109e107d430765 |
| v015 | 10.0.404 | c34a5dfcd4fee18f34577cab35371c2173d5f03c |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 30 | 1134.807 | 1034.140 | 1405.305 | 371.165 |
| head | dispatch | total | 35 | 8.481 | 6.943 | 9.683 | 2.740 |
| head | dispatch | lane | 35 | 0.694 | 0.301 | 4.784 | 4.483 |
| head | dispatch | dotnet | 35 | 5.360 | 3.143 | 8.201 | 5.059 |
| head | frame_apply | total | 35 | 3.389 | 1.662 | 5.680 | 4.018 |
| head | click_to_content | total | 35 | 11.957 | 10.522 | 16.973 | 6.451 |
| v015 | boot | total | 30 | 1118.411 | 1054.519 | 1266.617 | 212.098 |
| v015 | dispatch | total | 35 | 0.231 | 0.152 | 1.322 | 1.170 |
| v015 | dispatch | lane | 35 | 0.197 | 0.117 | 0.537 | 0.420 |
| v015 | dispatch | dotnet | 35 | 0.030 | 0.021 | 0.074 | 0.054 |
| v015 | frame_apply | total | 35 | 1.744 | 1.330 | 3.363 | 2.033 |
| v015 | click_to_content | total | 35 | 3.170 | 1.948 | 4.653 | 2.705 |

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
| head | dispatch | total | 1 | 5 | 8.614 |
| head | dispatch | total | 2 | 5 | 8.723 |
| head | dispatch | total | 3 | 5 | 8.378 |
| head | dispatch | total | 4 | 5 | 7.688 |
| head | dispatch | total | 5 | 5 | 9.958 |
| head | dispatch | total | 6 | 5 | 8.938 |
| head | dispatch | total | 7 | 5 | 6.986 |
| head | dispatch | lane | 1 | 5 | 5.597 |
| head | dispatch | lane | 2 | 5 | 5.303 |
| head | dispatch | lane | 3 | 5 | 0.972 |
| head | dispatch | lane | 4 | 5 | 0.419 |
| head | dispatch | lane | 5 | 5 | 0.334 |
| head | dispatch | lane | 6 | 5 | 3.274 |
| head | dispatch | lane | 7 | 5 | 0.265 |
| head | dispatch | dotnet | 1 | 5 | 2.699 |
| head | dispatch | dotnet | 2 | 5 | 3.265 |
| head | dispatch | dotnet | 3 | 5 | 5.929 |
| head | dispatch | dotnet | 4 | 5 | 7.276 |
| head | dispatch | dotnet | 5 | 5 | 6.631 |
| head | dispatch | dotnet | 6 | 5 | 5.207 |
| head | dispatch | dotnet | 7 | 5 | 6.292 |
| head | frame_apply | total | 1 | 5 | 1.400 |
| head | frame_apply | total | 2 | 5 | 7.533 |
| head | frame_apply | total | 3 | 5 | 3.178 |
| head | frame_apply | total | 4 | 5 | 1.949 |
| head | frame_apply | total | 5 | 5 | 4.117 |
| head | frame_apply | total | 6 | 5 | 3.300 |
| head | frame_apply | total | 7 | 5 | 3.829 |
| head | click_to_content | total | 1 | 5 | 10.331 |
| head | click_to_content | total | 2 | 5 | 15.772 |
| head | click_to_content | total | 3 | 5 | 14.810 |
| head | click_to_content | total | 4 | 5 | 10.727 |
| head | click_to_content | total | 5 | 5 | 11.505 |
| head | click_to_content | total | 6 | 5 | 16.963 |
| head | click_to_content | total | 7 | 5 | 12.963 |
| v015 | dispatch | total | 1 | 5 | 0.231 |
| v015 | dispatch | total | 2 | 5 | 0.147 |
| v015 | dispatch | total | 3 | 5 | 0.217 |
| v015 | dispatch | total | 4 | 5 | 0.311 |
| v015 | dispatch | total | 5 | 5 | 0.205 |
| v015 | dispatch | total | 6 | 5 | 0.128 |
| v015 | dispatch | total | 7 | 5 | 0.777 |
| v015 | dispatch | lane | 1 | 5 | 0.164 |
| v015 | dispatch | lane | 2 | 5 | 0.104 |
| v015 | dispatch | lane | 3 | 5 | 0.171 |
| v015 | dispatch | lane | 4 | 5 | 0.247 |
| v015 | dispatch | lane | 5 | 5 | 0.175 |
| v015 | dispatch | lane | 6 | 5 | 0.114 |
| v015 | dispatch | lane | 7 | 5 | 0.752 |
| v015 | dispatch | dotnet | 1 | 5 | 0.024 |
| v015 | dispatch | dotnet | 2 | 5 | 0.043 |
| v015 | dispatch | dotnet | 3 | 5 | 0.031 |
| v015 | dispatch | dotnet | 4 | 5 | 0.061 |
| v015 | dispatch | dotnet | 5 | 5 | 0.030 |
| v015 | dispatch | dotnet | 6 | 5 | 0.027 |
| v015 | dispatch | dotnet | 7 | 5 | 0.025 |
| v015 | frame_apply | total | 1 | 5 | 2.163 |
| v015 | frame_apply | total | 2 | 5 | 1.242 |
| v015 | frame_apply | total | 3 | 5 | 2.764 |
| v015 | frame_apply | total | 4 | 5 | 3.352 |
| v015 | frame_apply | total | 5 | 5 | 3.374 |
| v015 | frame_apply | total | 6 | 5 | 1.541 |
| v015 | frame_apply | total | 7 | 5 | 1.744 |
| v015 | click_to_content | total | 1 | 5 | 2.783 |
| v015 | click_to_content | total | 2 | 5 | 1.662 |
| v015 | click_to_content | total | 3 | 5 | 3.438 |
| v015 | click_to_content | total | 4 | 5 | 3.896 |
| v015 | click_to_content | total | 5 | 5 | 4.065 |
| v015 | click_to_content | total | 6 | 5 | 2.006 |
| v015 | click_to_content | total | 7 | 5 | 2.796 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 35 | 0 of 30 |
| v015 | 0 of 35 | 0 of 30 |


A run fails above 5% dropped or with fewer than 30 samples (--min-runs).
