# ETABS 22.7.0.4095 - Example 02

Source ETABS Example 02.pdf, revision 0. Half a unit in the last published decimal place. Station in inches.

[Machine-readable evidence](comparison.json) includes solver settings and source hashes. Input units kN_m_C. Results use kip_in_F.

| Page | Case | Object | Station | Field | Unit | Expected | Actual | Absolute error | Limit | Outcome |
|---|---|---|---|---|---|---|---|---|---|---|
| 2 | Modal | mode 1 |  | Period | s | 0.4414 | 0.441350002321 | 4.99977E-05 | 5E-05 | matched |
| 2 | Modal | mode 1 |  | Derived eigenvalue | 1/s^2 | 202.62595701672043 | 202.671867978 | 0.045911 | 0.04591309270188049 | provisional |
| 2 | Modal | mode 2 |  | Period | s | 0.1575 | 0.157515787783 | 1.57878E-05 | 5E-05 | matched |
| 2 | Modal | mode 2 |  | Derived eigenvalue | 1/s^2 | 1591.4706013346408 | 1591.15159161 | 0.31901 | 1.0109388986572867 | provisional |
| 2 | Modal | mode 3 |  | Period | s | 0.109 | 0.109004129746 | 4.12975E-06 | 5E-05 | matched |
| 2 | Modal | mode 3 |  | Derived eigenvalue | 1/s^2 | 3322.819426341001 | 3322.56765348 | 0.251773 | 3.050557035926886 | provisional |
| 3 | SPEC2 | 1 | 0 | M3 | kip-in | 11730 | 11729.775738 | 0.224262 | 0.5 | matched |
| 3 | SPEC2 | 3 |  | U2 | in | 0.955 | 0.955246105473 | 0.000246105 | 0.0005 | matched |
| 3 | SPEC2 | 5 |  | U2 | in | 1.716 | 1.71553047009 | 0.00046953 | 0.0005 | matched |
| 3 | SPEC2 | 7 |  | U2 | in | 2.139 | 2.13893877147 | 6.12285E-05 | 0.0005 | matched |