# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 8e015ffd468e6cb7c022625ae7109e107d430765 |
| v015 | 10.0.404 | c34a5dfcd4fee18f34577cab35371c2173d5f03c |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 30 | 976.282 | 899.728 | 1062.283 | 162.555 |
| head | boot_fully_drawn | total | 30 | 1535.500 | 1456.250 | 1671.250 | 215.000 |
| head | boot_total_time | total | 30 | 1309.000 | 1244.500 | 1420.000 | 175.500 |
| head | dispatch | total | 35 | 2.090 | 1.296 | 6.122 | 4.826 |
| head | dispatch | lane | 35 | 1.186 | 0.833 | 2.201 | 1.367 |
| head | dispatch | dotnet | 35 | 0.460 | 0.111 | 3.561 | 3.450 |
| head | frame_apply | total | 35 | 21.143 | 15.813 | 24.100 | 8.287 |
| head | click_to_content | total | 35 | 27.712 | 22.381 | 34.155 | 11.774 |
| v015 | boot | total | 30 | 995.601 | 911.537 | 1125.338 | 213.800 |
| v015 | boot_fully_drawn | total | 30 | 1532.000 | 1452.750 | 1698.250 | 245.500 |
| v015 | boot_total_time | total | 30 | 1327.000 | 1227.750 | 1435.750 | 208.000 |
| v015 | dispatch | total | 35 | 3.967 | 1.375 | 6.881 | 5.506 |
| v015 | dispatch | lane | 35 | 2.088 | 1.353 | 5.499 | 4.146 |
| v015 | dispatch | dotnet | 35 | 0.044 | 0.023 | 0.082 | 0.059 |
| v015 | frame_apply | total | 35 | 20.077 | 16.509 | 26.135 | 9.625 |
| v015 | click_to_content | total | 35 | 37.048 | 30.123 | 44.678 | 14.555 |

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
| head | dispatch | total | 1 | 5 | 1.376 |
| head | dispatch | total | 2 | 5 | 2.121 |
| head | dispatch | total | 3 | 5 | 1.350 |
| head | dispatch | total | 4 | 5 | 1.050 |
| head | dispatch | total | 5 | 5 | 3.071 |
| head | dispatch | total | 6 | 5 | 2.834 |
| head | dispatch | total | 7 | 5 | 3.265 |
| head | dispatch | lane | 1 | 5 | 1.125 |
| head | dispatch | lane | 2 | 5 | 1.187 |
| head | dispatch | lane | 3 | 5 | 0.837 |
| head | dispatch | lane | 4 | 5 | 0.966 |
| head | dispatch | lane | 5 | 5 | 2.411 |
| head | dispatch | lane | 6 | 5 | 0.952 |
| head | dispatch | lane | 7 | 5 | 1.325 |
| head | dispatch | dotnet | 1 | 5 | 0.193 |
| head | dispatch | dotnet | 2 | 5 | 1.100 |
| head | dispatch | dotnet | 3 | 5 | 0.164 |
| head | dispatch | dotnet | 4 | 5 | 0.167 |
| head | dispatch | dotnet | 5 | 5 | 0.460 |
| head | dispatch | dotnet | 6 | 5 | 1.689 |
| head | dispatch | dotnet | 7 | 5 | 1.149 |
| head | frame_apply | total | 1 | 5 | 22.405 |
| head | frame_apply | total | 2 | 5 | 24.609 |
| head | frame_apply | total | 3 | 5 | 15.178 |
| head | frame_apply | total | 4 | 5 | 23.283 |
| head | frame_apply | total | 5 | 5 | 18.210 |
| head | frame_apply | total | 6 | 5 | 19.565 |
| head | frame_apply | total | 7 | 5 | 23.093 |
| head | click_to_content | total | 1 | 5 | 34.701 |
| head | click_to_content | total | 2 | 5 | 27.712 |
| head | click_to_content | total | 3 | 5 | 17.305 |
| head | click_to_content | total | 4 | 5 | 27.247 |
| head | click_to_content | total | 5 | 5 | 24.863 |
| head | click_to_content | total | 6 | 5 | 26.272 |
| head | click_to_content | total | 7 | 5 | 31.764 |
| v015 | dispatch | total | 1 | 5 | 5.112 |
| v015 | dispatch | total | 2 | 5 | 1.607 |
| v015 | dispatch | total | 3 | 5 | 5.475 |
| v015 | dispatch | total | 4 | 5 | 2.085 |
| v015 | dispatch | total | 5 | 5 | 15.639 |
| v015 | dispatch | total | 6 | 5 | 4.594 |
| v015 | dispatch | total | 7 | 5 | 1.196 |
| v015 | dispatch | lane | 1 | 5 | 5.055 |
| v015 | dispatch | lane | 2 | 5 | 1.545 |
| v015 | dispatch | lane | 3 | 5 | 1.998 |
| v015 | dispatch | lane | 4 | 5 | 1.547 |
| v015 | dispatch | lane | 5 | 5 | 7.455 |
| v015 | dispatch | lane | 6 | 5 | 4.512 |
| v015 | dispatch | lane | 7 | 5 | 1.174 |
| v015 | dispatch | dotnet | 1 | 5 | 0.020 |
| v015 | dispatch | dotnet | 2 | 5 | 0.054 |
| v015 | dispatch | dotnet | 3 | 5 | 0.081 |
| v015 | dispatch | dotnet | 4 | 5 | 0.029 |
| v015 | dispatch | dotnet | 5 | 5 | 0.044 |
| v015 | dispatch | dotnet | 6 | 5 | 0.068 |
| v015 | dispatch | dotnet | 7 | 5 | 0.024 |
| v015 | frame_apply | total | 1 | 5 | 18.909 |
| v015 | frame_apply | total | 2 | 5 | 19.959 |
| v015 | frame_apply | total | 3 | 5 | 26.766 |
| v015 | frame_apply | total | 4 | 5 | 28.325 |
| v015 | frame_apply | total | 5 | 5 | 17.661 |
| v015 | frame_apply | total | 6 | 5 | 18.472 |
| v015 | frame_apply | total | 7 | 5 | 25.021 |
| v015 | click_to_content | total | 1 | 5 | 30.917 |
| v015 | click_to_content | total | 2 | 5 | 26.855 |
| v015 | click_to_content | total | 3 | 5 | 34.383 |
| v015 | click_to_content | total | 4 | 5 | 41.717 |
| v015 | click_to_content | total | 5 | 5 | 40.785 |
| v015 | click_to_content | total | 6 | 5 | 45.216 |
| v015 | click_to_content | total | 7 | 5 | 33.391 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 35 | 0 of 30 |
| v015 | 0 of 35 | 0 of 30 |


A run fails above 5% dropped or with fewer than 30 samples (--min-runs).
