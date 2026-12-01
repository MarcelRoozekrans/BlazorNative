# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 3872b662 |
| v015 | 10.0.404 | c34a5dfc |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 20 | 348.842 | 329.117 | 356.099 | 26.981 |
| head | boot_fully_drawn | total | 20 | 425.000 | 408.000 | 448.000 | 40.000 |
| head | boot_total_time | total | 20 | 351.500 | 330.750 | 373.250 | 42.500 |
| head | dispatch | total | 25 | 0.623 | 0.530 | 0.923 | 0.393 |
| head | dispatch | lane | 25 | 0.469 | 0.371 | 0.742 | 0.372 |
| head | dispatch | dotnet | 25 | 0.140 | 0.094 | 0.310 | 0.216 |
| head | frame_apply | total | 25 | 7.563 | 7.006 | 7.961 | 0.955 |
| head | click_to_content | total | 25 | 8.572 | 8.096 | 9.161 | 1.065 |
| v015 | boot | total | 20 | 338.237 | 321.879 | 349.263 | 27.384 |
| v015 | boot_fully_drawn | total | 20 | 419.500 | 392.000 | 431.250 | 39.250 |
| v015 | boot_total_time | total | 20 | 350.000 | 340.000 | 373.250 | 33.250 |
| v015 | dispatch | total | 25 | 0.617 | 0.361 | 0.961 | 0.600 |
| v015 | dispatch | lane | 25 | 0.593 | 0.344 | 0.849 | 0.505 |
| v015 | dispatch | dotnet | 25 | 0.020 | 0.017 | 0.065 | 0.048 |
| v015 | frame_apply | total | 25 | 6.517 | 5.930 | 6.988 | 1.058 |
| v015 | click_to_content | total | 25 | 7.778 | 6.973 | 8.850 | 1.877 |

## Per process

Each `<kind>-<run>.log` is one process. Run 0 is excluded. The click metrics have one median per process.

| side | kind | processes |
|---|---|---|
| head | boot | 20 |
| head | click | 5 |
| v015 | boot | 20 |
| v015 | click | 5 |

| side | metric | part | run | n | median |
|---|---|---|---|---|---|
| head | dispatch | total | 1 | 5 | 0.580 |
| head | dispatch | total | 2 | 5 | 0.840 |
| head | dispatch | total | 3 | 5 | 0.664 |
| head | dispatch | total | 4 | 5 | 0.530 |
| head | dispatch | total | 5 | 5 | 0.570 |
| head | dispatch | lane | 1 | 5 | 0.437 |
| head | dispatch | lane | 2 | 5 | 0.555 |
| head | dispatch | lane | 3 | 5 | 0.452 |
| head | dispatch | lane | 4 | 5 | 0.368 |
| head | dispatch | lane | 5 | 5 | 0.443 |
| head | dispatch | dotnet | 1 | 5 | 0.129 |
| head | dispatch | dotnet | 2 | 5 | 0.194 |
| head | dispatch | dotnet | 3 | 5 | 0.108 |
| head | dispatch | dotnet | 4 | 5 | 0.096 |
| head | dispatch | dotnet | 5 | 5 | 0.140 |
| head | frame_apply | total | 1 | 5 | 7.711 |
| head | frame_apply | total | 2 | 5 | 7.410 |
| head | frame_apply | total | 3 | 5 | 6.889 |
| head | frame_apply | total | 4 | 5 | 7.961 |
| head | frame_apply | total | 5 | 5 | 7.563 |
| head | click_to_content | total | 1 | 5 | 8.699 |
| head | click_to_content | total | 2 | 5 | 8.572 |
| head | click_to_content | total | 3 | 5 | 8.011 |
| head | click_to_content | total | 4 | 5 | 8.800 |
| head | click_to_content | total | 5 | 5 | 8.567 |
| v015 | dispatch | total | 1 | 5 | 0.518 |
| v015 | dispatch | total | 2 | 5 | 0.690 |
| v015 | dispatch | total | 3 | 5 | 0.733 |
| v015 | dispatch | total | 4 | 5 | 0.571 |
| v015 | dispatch | total | 5 | 5 | 0.399 |
| v015 | dispatch | lane | 1 | 5 | 0.498 |
| v015 | dispatch | lane | 2 | 5 | 0.676 |
| v015 | dispatch | lane | 3 | 5 | 0.708 |
| v015 | dispatch | lane | 4 | 5 | 0.555 |
| v015 | dispatch | lane | 5 | 5 | 0.382 |
| v015 | dispatch | dotnet | 1 | 5 | 0.017 |
| v015 | dispatch | dotnet | 2 | 5 | 0.018 |
| v015 | dispatch | dotnet | 3 | 5 | 0.025 |
| v015 | dispatch | dotnet | 4 | 5 | 0.018 |
| v015 | dispatch | dotnet | 5 | 5 | 0.017 |
| v015 | frame_apply | total | 1 | 5 | 6.227 |
| v015 | frame_apply | total | 2 | 5 | 6.697 |
| v015 | frame_apply | total | 3 | 5 | 6.644 |
| v015 | frame_apply | total | 4 | 5 | 6.867 |
| v015 | frame_apply | total | 5 | 5 | 5.830 |
| v015 | click_to_content | total | 1 | 5 | 7.371 |
| v015 | click_to_content | total | 2 | 5 | 8.591 |
| v015 | click_to_content | total | 3 | 5 | 8.301 |
| v015 | click_to_content | total | 4 | 5 | 8.461 |
| v015 | click_to_content | total | 5 | 5 | 7.193 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 25 | 0 of 20 |
| v015 | 0 of 25 | 0 of 20 |


A run fails above 5% dropped or with fewer than 20 samples (--min-runs).
