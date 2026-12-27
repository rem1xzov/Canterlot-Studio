import sys

sys.path.insert(0, ".")
from shop import total

assert total(7, 3) == 21
print("TOTAL OK")
