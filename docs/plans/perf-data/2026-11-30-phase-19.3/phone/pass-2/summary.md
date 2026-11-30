# Perf summary

Run 0 is warm-up and is excluded. Values are milliseconds. Quartiles use linear interpolation (numpy default).

| side | sdk | commit |
|---|---|---|
| head | 11.0.100 | 3872b662 |
| v015 | 10.0.404 | c34a5dfc |

| side | metric | part | n | median | Q1 | Q3 | IQR |
|---|---|---|---|---|---|---|---|
| head | boot | total | 20 | 334.818 | 321.880 | 349.312 | 27.432 |
| head | boot_fully_drawn | total | 20 | 418.000 | 398.750 | 435.000 | 36.250 |
| head | boot_total_time | total | 20 | 347.000 | 332.750 | 357.250 | 24.500 |
| head | dispatch | total | 25 | 0.660 | 0.512 | 1.196 | 0.684 |
| head | dispatch | lane | 25 | 0.526 | 0.407 | 0.717 | 0.310 |
| head | dispatch | dotnet | 25 | 0.134 | 0.095 | 0.313 | 0.218 |
| head | frame_apply | total | 25 | 6.919 | 6.467 | 7.862 | 1.395 |
| head | click_to_content | total | 25 | 8.218 | 7.633 | 9.816 | 2.183 |
| v015 | boot | total | 20 | 333.945 | 320.753 | 342.429 | 21.676 |
| v015 | boot_fully_drawn | total | 20 | 412.000 | 401.750 | 424.000 | 22.250 |
| v015 | boot_total_time | total | 20 | 360.000 | 342.500 | 367.250 | 24.750 |
| v015 | dispatch | total | 25 | 0.524 | 0.411 | 1.077 | 0.666 |
| v015 | dispatch | lane | 25 | 0.494 | 0.394 | 1.027 | 0.633 |
| v015 | dispatch | dotnet | 25 | 0.020 | 0.017 | 0.051 | 0.034 |
| v015 | frame_apply | total | 25 | 7.045 | 6.331 | 8.387 | 2.056 |
| v015 | click_to_content | total | 25 | 8.429 | 7.159 | 11.022 | 3.863 |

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
| head | dispatch | total | 1 | 5 | 0.800 |
| head | dispatch | total | 2 | 5 | 0.691 |
| head | dispatch | total | 3 | 5 | 0.508 |
| head | dispatch | total | 4 | 5 | 1.169 |
| head | dispatch | total | 5 | 5 | 0.551 |
| head | dispatch | lane | 1 | 5 | 0.717 |
| head | dispatch | lane | 2 | 5 | 0.520 |
| head | dispatch | lane | 3 | 5 | 0.351 |
| head | dispatch | lane | 4 | 5 | 0.607 |
| head | dispatch | lane | 5 | 5 | 0.429 |
| head | dispatch | dotnet | 1 | 5 | 0.090 |
| head | dispatch | dotnet | 2 | 5 | 0.140 |
| head | dispatch | dotnet | 3 | 5 | 0.186 |
| head | dispatch | dotnet | 4 | 5 | 0.103 |
| head | dispatch | dotnet | 5 | 5 | 0.123 |
| head | frame_apply | total | 1 | 5 | 7.207 |
| head | frame_apply | total | 2 | 5 | 9.243 |
| head | frame_apply | total | 3 | 5 | 6.844 |
| head | frame_apply | total | 4 | 5 | 6.924 |
| head | frame_apply | total | 5 | 5 | 6.347 |
| head | click_to_content | total | 1 | 5 | 8.298 |
| head | click_to_content | total | 2 | 5 | 11.126 |
| head | click_to_content | total | 3 | 5 | 7.767 |
| head | click_to_content | total | 4 | 5 | 8.663 |
| head | click_to_content | total | 5 | 5 | 7.319 |
| v015 | dispatch | total | 1 | 5 | 0.719 |
| v015 | dispatch | total | 2 | 5 | 0.511 |
| v015 | dispatch | total | 3 | 5 | 0.390 |
| v015 | dispatch | total | 4 | 5 | 0.490 |
| v015 | dispatch | total | 5 | 5 | 0.793 |
| v015 | dispatch | lane | 1 | 5 | 0.434 |
| v015 | dispatch | lane | 2 | 5 | 0.494 |
| v015 | dispatch | lane | 3 | 5 | 0.373 |
| v015 | dispatch | lane | 4 | 5 | 0.472 |
| v015 | dispatch | lane | 5 | 5 | 0.767 |
| v015 | dispatch | dotnet | 1 | 5 | 0.030 |
| v015 | dispatch | dotnet | 2 | 5 | 0.020 |
| v015 | dispatch | dotnet | 3 | 5 | 0.019 |
| v015 | dispatch | dotnet | 4 | 5 | 0.018 |
| v015 | dispatch | dotnet | 5 | 5 | 0.026 |
| v015 | frame_apply | total | 1 | 5 | 6.488 |
| v015 | frame_apply | total | 2 | 5 | 6.931 |
| v015 | frame_apply | total | 3 | 5 | 5.919 |
| v015 | frame_apply | total | 4 | 5 | 8.387 |
| v015 | frame_apply | total | 5 | 5 | 7.045 |
| v015 | click_to_content | total | 1 | 5 | 7.449 |
| v015 | click_to_content | total | 2 | 5 | 7.859 |
| v015 | click_to_content | total | 3 | 5 | 6.682 |
| v015 | click_to_content | total | 4 | 5 | 9.442 |
| v015 | click_to_content | total | 5 | 5 | 8.429 |

## Dropped samples

| side | clicks dropped | boots dropped |
|---|---|---|
| head | 0 of 25 | 0 of 20 |
| v015 | 0 of 25 | 0 of 20 |


A run fails above 5% dropped or with fewer than 20 samples (--min-runs).
