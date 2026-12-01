# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 8e015ffd468e6cb7c022625ae7109e107d430765 |
| v015 | 10.0.404 | c34a5dfcd4fee18f34577cab35371c2173d5f03c |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 30 | 912.631 | 861.032 | 1038.131 | 177.099 |
| head | boot_fully_drawn | total | 30 | 1434.000 | 1365.750 | 1458.250 | 92.500 |
| head | boot_total_time | total | 30 | 1194.000 | 1147.250 | 1286.500 | 139.250 |
| head | dispatch | total | 35 | 3.204 | 1.129 | 9.784 | 8.655 |
| head | dispatch | lane | 35 | 1.556 | 0.728 | 3.880 | 3.152 |
| head | dispatch | dotnet | 35 | 0.310 | 0.118 | 0.976 | 0.858 |
| head | frame_apply | total | 35 | 23.058 | 18.063 | 28.226 | 10.163 |
| head | click_to_content | total | 35 | 32.418 | 25.195 | 44.508 | 19.314 |
| v015 | boot | total | 30 | 924.777 | 825.805 | 1026.225 | 200.420 |
| v015 | boot_fully_drawn | total | 30 | 1363.500 | 1290.250 | 1419.000 | 128.750 |
| v015 | boot_total_time | total | 30 | 1144.000 | 1115.250 | 1250.750 | 135.500 |
| v015 | dispatch | total | 35 | 1.884 | 1.287 | 4.652 | 3.365 |
| v015 | dispatch | lane | 35 | 1.832 | 1.272 | 3.712 | 2.440 |
| v015 | dispatch | dotnet | 35 | 0.033 | 0.021 | 0.050 | 0.030 |
| v015 | frame_apply | total | 35 | 15.829 | 12.455 | 23.820 | 11.366 |
| v015 | click_to_content | total | 35 | 33.262 | 21.506 | 41.161 | 19.655 |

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
| head | dispatch | total | 1 | 5 | 2.174 |
| head | dispatch | total | 2 | 5 | 9.789 |
| head | dispatch | total | 3 | 5 | 3.484 |
| head | dispatch | total | 4 | 5 | 1.074 |
| head | dispatch | total | 5 | 5 | 1.676 |
| head | dispatch | total | 6 | 5 | 3.204 |
| head | dispatch | total | 7 | 5 | 4.076 |
| head | dispatch | lane | 1 | 5 | 1.774 |
| head | dispatch | lane | 2 | 5 | 2.488 |
| head | dispatch | lane | 3 | 5 | 1.175 |
| head | dispatch | lane | 4 | 5 | 0.544 |
| head | dispatch | lane | 5 | 5 | 1.556 |
| head | dispatch | lane | 6 | 5 | 2.392 |
| head | dispatch | lane | 7 | 5 | 1.901 |
| head | dispatch | dotnet | 1 | 5 | 0.354 |
| head | dispatch | dotnet | 2 | 5 | 0.129 |
| head | dispatch | dotnet | 3 | 5 | 0.876 |
| head | dispatch | dotnet | 4 | 5 | 0.543 |
| head | dispatch | dotnet | 5 | 5 | 0.120 |
| head | dispatch | dotnet | 6 | 5 | 0.492 |
| head | dispatch | dotnet | 7 | 5 | 0.179 |
| head | frame_apply | total | 1 | 5 | 20.587 |
| head | frame_apply | total | 2 | 5 | 21.092 |
| head | frame_apply | total | 3 | 5 | 16.820 |
| head | frame_apply | total | 4 | 5 | 21.660 |
| head | frame_apply | total | 5 | 5 | 24.331 |
| head | frame_apply | total | 6 | 5 | 19.474 |
| head | frame_apply | total | 7 | 5 | 30.706 |
| head | click_to_content | total | 1 | 5 | 43.006 |
| head | click_to_content | total | 2 | 5 | 31.374 |
| head | click_to_content | total | 3 | 5 | 32.418 |
| head | click_to_content | total | 4 | 5 | 32.282 |
| head | click_to_content | total | 5 | 5 | 34.951 |
| head | click_to_content | total | 6 | 5 | 29.776 |
| head | click_to_content | total | 7 | 5 | 35.873 |
| v015 | dispatch | total | 1 | 5 | 3.706 |
| v015 | dispatch | total | 2 | 5 | 0.674 |
| v015 | dispatch | total | 3 | 5 | 2.287 |
| v015 | dispatch | total | 4 | 5 | 1.346 |
| v015 | dispatch | total | 5 | 5 | 4.591 |
| v015 | dispatch | total | 6 | 5 | 1.160 |
| v015 | dispatch | total | 7 | 5 | 1.865 |
| v015 | dispatch | lane | 1 | 5 | 3.687 |
| v015 | dispatch | lane | 2 | 5 | 0.658 |
| v015 | dispatch | lane | 3 | 5 | 2.263 |
| v015 | dispatch | lane | 4 | 5 | 1.313 |
| v015 | dispatch | lane | 5 | 5 | 2.678 |
| v015 | dispatch | lane | 6 | 5 | 1.134 |
| v015 | dispatch | lane | 7 | 5 | 1.832 |
| v015 | dispatch | dotnet | 1 | 5 | 0.038 |
| v015 | dispatch | dotnet | 2 | 5 | 0.022 |
| v015 | dispatch | dotnet | 3 | 5 | 0.033 |
| v015 | dispatch | dotnet | 4 | 5 | 0.032 |
| v015 | dispatch | dotnet | 5 | 5 | 0.021 |
| v015 | dispatch | dotnet | 6 | 5 | 0.040 |
| v015 | dispatch | dotnet | 7 | 5 | 0.033 |
| v015 | frame_apply | total | 1 | 5 | 17.995 |
| v015 | frame_apply | total | 2 | 5 | 15.829 |
| v015 | frame_apply | total | 3 | 5 | 13.039 |
| v015 | frame_apply | total | 4 | 5 | 13.763 |
| v015 | frame_apply | total | 5 | 5 | 14.843 |
| v015 | frame_apply | total | 6 | 5 | 21.028 |
| v015 | frame_apply | total | 7 | 5 | 12.461 |
| v015 | click_to_content | total | 1 | 5 | 33.894 |
| v015 | click_to_content | total | 2 | 5 | 33.472 |
| v015 | click_to_content | total | 3 | 5 | 21.875 |
| v015 | click_to_content | total | 4 | 5 | 41.083 |
| v015 | click_to_content | total | 5 | 5 | 21.829 |
| v015 | click_to_content | total | 6 | 5 | 31.386 |
| v015 | click_to_content | total | 7 | 5 | 36.085 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 35 | 0 of 30 |
| v015 | 0 of 35 | 0 of 30 |


A run fails above 5% dropped or with fewer than 30 samples (--min-runs).
