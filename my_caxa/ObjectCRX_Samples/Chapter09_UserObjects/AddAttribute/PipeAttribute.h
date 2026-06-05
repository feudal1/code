#pragma once
#include "dbmain.h"

CRX_DEFINE_CLSID(A085A2C7-8270-4D50-A6D2-5899C1092511,CPipeAttribute)
class CPipeAttribute :
	public CRxDbObject
{
public:
	CRX_DECLARE_DYNCREATE(CPipeAttribute) ;
	CPipeAttribute( ICxCrxObject* i_pCrxObject );

protected:
	static CAXA::UInt32 kCurrentVersionNumber ;

public:
// 	CPipeAttribute () ;
	virtual ~CPipeAttribute () ;

	//文件的读写
	virtual CDraft::ErrorStatus saveData(CRxDbDatabase* i_pDataBase, IStream *i_pStm);
	virtual CDraft::ErrorStatus loadData(CRxDbDatabase* i_pDataBase, IStream *i_pStm);

public:
	//管径
	double m_dRadius;
	//壁厚
	double m_dThickness;
	//埋深
	double m_dDeep;
	//材质
	TCHAR m_cMaterial[128];
};

