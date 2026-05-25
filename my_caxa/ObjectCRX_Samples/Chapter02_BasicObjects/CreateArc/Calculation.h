#pragma once
#include "gepnt2d.h"
#include "gepnt3d.h"

class CCalculation
{
public:
	CCalculation(void);
	~CCalculation(void);
public:
	static CRxGePoint3d CCalculation::Pt2dTo3d(CRxGePoint2d pt);
	static double CCalculation::PI();
};

